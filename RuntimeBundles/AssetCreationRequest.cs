using System;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace RuntimeBundles
{
    public sealed class AssetCreationRequest<T> :
#if IL2CPP_INTEROP
        IEnumerator
#else
        CustomYieldInstruction
#endif
        where T : UnityEngine.Object
    {
        private Task<byte[]> build;
        private readonly string address;
        private readonly Action<T, AssetBundle> onLoaded;
        private readonly CancellationToken cancellation;
        private AssetBundleCreateRequest loading;
        private AssetBundleRequest asset;
        private AssetBundle bundle;
        private bool done;
        private bool advancing;
        private int cancelRequested;
        private readonly int ownerThread;

        public T Result { get; private set; }
        public Exception Error { get; private set; }
        public bool IsDone { get { Poll(); return done; } }
        public bool IsCanceled { get; private set; }

        internal AssetCreationRequest(Func<byte[]> builder, string address, Action<T, AssetBundle> onLoaded, CancellationToken cancellation)
        {
            this.address = address;
            this.onLoaded = onLoaded;
            this.cancellation = cancellation;
            ownerThread = Thread.CurrentThread.ManagedThreadId;
            build = Task.Run(builder, cancellation);
            _ = build.ContinueWith(ObserveFailure, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

#if IL2CPP_INTEROP
        public object Current => null;
        public bool MoveNext() { return keepWaiting; }
        public void Reset() { }

        public bool keepWaiting
#else
        public override bool keepWaiting
#endif
        {
            get
            {
                Poll();
                return !done;
            }
        }

        private void Poll()
        {
            if (Thread.CurrentThread.ManagedThreadId != ownerThread)
                throw new InvalidOperationException("Poll asset creation requests on Unity's main thread.");
            if (done || advancing) return;
            advancing = true;
            try { Advance(); }
            catch (Exception error) { Finish(error); }
            finally { advancing = false; }
        }

        public void Cancel() { Interlocked.Exchange(ref cancelRequested, 1); }

        private bool CancellationRequested => cancellation.IsCancellationRequested || Volatile.Read(ref cancelRequested) != 0;

        private static void ObserveFailure(Task<byte[]> task) { _ = task.Exception; }

        private void OnOperationCompleted(AsyncOperation operation) { Poll(); }

        private void RegisterCompletion(AsyncOperation operation)
        {
#if IL2CPP_INTEROP
            operation.add_completed(new Action<AsyncOperation>(OnOperationCompleted));
#else
            operation.completed += OnOperationCompleted;
#endif
        }

        private void Advance()
        {
            if (loading == null)
            {
                if (!build.IsCompleted) return;
                if (CancellationRequested || build.IsCanceled) { FinishCanceled(); return; }
                if (build.IsFaulted) { Finish(build.Exception.InnerException); return; }
                loading = AssetBundle.LoadFromMemoryAsync(build.Result);
                build = null;
                if (loading == null) throw new InvalidOperationException("Unity could not start loading the generated bundle.");
                RegisterCompletion(loading);
            }
            if (!loading.isDone) return;
            bundle = loading.assetBundle;
            if (asset != null && !asset.isDone) return;
            if (CancellationRequested) { FinishCanceled(); return; }
            if (bundle == null) throw new InvalidOperationException("Unity rejected the generated bundle.");
            if (asset == null)
            {
                asset = bundle.LoadAssetAsync<T>(address);
                RegisterCompletion(asset);
            }
            if (!asset.isDone) return;
#if IL2CPP_INTEROP
            Result = asset.asset == null ? null : asset.asset.Cast<T>();
#else
            Result = asset.asset as T;
#endif
            if (Result == null) throw new InvalidOperationException("Unity could not deserialize the generated asset.");
            if (Result is Shader shader && !shader.isSupported) throw new InvalidOperationException("Unity could not create a supported Shader.");
            onLoaded(Result, bundle);
            bundle = null;
            loading = null;
            asset = null;
            done = true;
        }

        private void FinishCanceled()
        {
            IsCanceled = true;
            Finish(new OperationCanceledException(cancellation));
        }

        private void Finish(Exception error)
        {
            if (bundle != null) bundle.Unload(true);
            bundle = null;
            Result = null;
            Error = error;
            loading = null;
            asset = null;
            build = null;
            done = true;
        }
    }
}
