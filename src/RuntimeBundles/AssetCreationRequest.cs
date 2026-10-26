using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace RuntimeBundles
{
    public sealed class AssetCreationRequest<T> : CustomYieldInstruction where T : UnityEngine.Object
    {
        private Task<byte[]> build;
        private readonly string address;
        private readonly Action<T, AssetBundle> retain;
        private readonly CancellationToken cancellation;
        private AssetBundleCreateRequest loading;
        private AssetBundleRequest asset;
        private AssetBundle bundle;
        private bool done;

        public T Result { get; private set; }
        public Exception Error { get; private set; }
        public bool IsDone { get { Poll(); return done; } }
        public bool IsCanceled { get; private set; }

        internal AssetCreationRequest(Func<byte[]> builder, string address, Action<T, AssetBundle> retain, CancellationToken cancellation)
        {
            this.address = address;
            this.retain = retain;
            this.cancellation = cancellation;
            build = Task.Run(builder, cancellation);
        }

        public override bool keepWaiting
        {
            get
            {
                Poll();
                return !done;
            }
        }

        private void Poll()
        {
            if (done) return;
            try { Advance(); }
            catch (Exception error) { Finish(error); }
        }

        private void Advance()
        {
            if (loading == null)
            {
                if (!build.IsCompleted) return;
                if (build.IsFaulted) { Finish(build.Exception.InnerException); return; }
                if (cancellation.IsCancellationRequested || build.IsCanceled) { FinishCanceled(); return; }
                loading = AssetBundle.LoadFromMemoryAsync(build.Result);
                build = null;
                if (loading == null) throw new InvalidOperationException("Unity could not start loading the generated bundle.");
            }
            if (!loading.isDone) return;
            bundle = loading.assetBundle;
            if (asset != null && !asset.isDone) return;
            if (cancellation.IsCancellationRequested) { FinishCanceled(); return; }
            if (bundle == null) throw new InvalidOperationException("Unity rejected the generated bundle.");
            if (asset == null) asset = bundle.LoadAssetAsync<T>(address);
            if (!asset.isDone) return;
            Result = asset.asset as T;
            if (Result == null) throw new InvalidOperationException("Unity could not deserialize the generated asset.");
            if (Result is Shader shader && !shader.isSupported) throw new InvalidOperationException("Unity could not create a supported Shader.");
            retain(Result, bundle);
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
