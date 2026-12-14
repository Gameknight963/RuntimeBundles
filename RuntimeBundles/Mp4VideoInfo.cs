using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RuntimeBundles
{
    public sealed class VideoAudioTrack
    {
        public ushort Channels { get; internal set; }
        public uint SampleRate { get; internal set; }
        public string Language { get; internal set; }
    }

    public sealed class Mp4VideoInfo
    {
        public uint Width { get; private set; }
        public uint Height { get; private set; }
        public uint PixelAspectNumerator { get; private set; } = 1;
        public uint PixelAspectDenominator { get; private set; } = 1;
        public ulong FrameCount { get; private set; }
        public double FrameRate { get; private set; }
        public double Duration => FrameCount / FrameRate;
        public IReadOnlyList<VideoAudioTrack> AudioTracks { get; private set; }

        public static Mp4VideoInfo Read(byte[] encodedVideo)
        {
            if (encodedVideo == null) throw new ArgumentNullException(nameof(encodedVideo));
            return new Parser(encodedVideo).Read();
        }

        private sealed class Parser
        {
            private readonly byte[] bytes;
            internal Parser(byte[] bytes) { this.bytes = bytes; }
            private readonly struct Box
            {
                internal readonly string Type;
                internal readonly int Data, End;
                internal Box(string type, int data, int end) { Type = type; Data = data; End = end; }
            }

            internal Mp4VideoInfo Read()
            {
                List<Box> top = Boxes(0, bytes.Length);
                Required(top, "ftyp");
                if (!top.Any(b => b.Type == "mdat")) throw new InvalidDataException("MP4 has no media data.");
                Box moov = Required(top, "moov");
                List<Box> movie = Boxes(moov.Data, moov.End);
                if (top.Any(b => b.Type == "moof") || movie.Any(b => b.Type == "mvex"))
                    throw new NotSupportedException("Fragmented MP4 is not supported. Remux it to a regular MP4 first.");
                Mp4VideoInfo result = new();
                List<VideoAudioTrack> audio = new();
                bool foundVideo = false;
                foreach (Box track in movie.Where(b => b.Type == "trak"))
                {
                    List<Box> trackBoxes = Boxes(track.Data, track.End);
                    Box mdia = Required(trackBoxes, "mdia");
                    List<Box> media = Boxes(mdia.Data, mdia.End);
                    Box handler = Required(media, "hdlr");
                    string kind = FourCC(handler.Data + 8, handler.End);
                    if (kind != "vide" && kind != "soun") continue;
                    Box header = Required(media, "mdhd");
                    Need(header.Data, 4, header.End);
                    int version = bytes[header.Data];
                    if (version > 1) throw new NotSupportedException("Unknown MP4 media header version.");
                    uint scale = U32(header.Data + (version == 1 ? 20 : 12), header.End);
                    ushort language = U16(header.Data + (version == 1 ? 32 : 20), header.End);
                    if (scale == 0) throw new InvalidDataException("MP4 media timescale is zero.");
                    Box minf = Required(media, "minf");
                    Box table = Required(Boxes(minf.Data, minf.End), "stbl");
                    List<Box> samples = Boxes(table.Data, table.End);
                    uint sampleCount = ValidateSamples(samples, top);
                    Box description = Required(samples, "stsd");
                    if (U32(description.Data + 4, description.End) != 1)
                        throw new NotSupportedException("Tracks with multiple sample descriptions are not supported.");
                    List<Box> entries = Boxes(description.Data + 8, description.End);
                    if (entries.Count != 1) throw new InvalidDataException("MP4 sample description count is incorrect.");
                    Box entry = entries[0];
                    if (kind == "vide")
                    {
                        if (foundVideo) throw new NotSupportedException("MP4 must contain exactly one video track.");
                        foundVideo = true;
                        if (entry.Type != "avc1" && entry.Type != "avc3")
                            throw new NotSupportedException("Video codec '" + entry.Type + "' is not supported; use H.264 MP4.");
                        result.Width = U16(entry.Data + 24, entry.End);
                        result.Height = U16(entry.Data + 26, entry.End);
                        if (result.Width == 0 || result.Height == 0) throw new InvalidDataException("Invalid video dimensions.");
                        List<Box> extensions = Boxes(entry.Data + 78, entry.End);
                        Required(extensions, "avcC");
                        Box[] aspect = extensions.Where(b => b.Type == "pasp").ToArray();
                        if (aspect.Length > 0)
                        {
                            result.PixelAspectNumerator = U32(aspect[0].Data, aspect[0].End);
                            result.PixelAspectDenominator = U32(aspect[0].Data + 4, aspect[0].End);
                            if (result.PixelAspectNumerator == 0 || result.PixelAspectDenominator == 0)
                                throw new InvalidDataException("Invalid pixel aspect ratio.");
                        }
                        Box timing = Required(samples, "stts");
                        uint timingCount = U32(timing.Data + 4, timing.End);
                        if (timingCount > (timing.End - timing.Data - 8) / 8)
                            throw new InvalidDataException("Truncated MP4 timing table.");
                        ulong frames = 0, ticks = 0;
                        for (int i = 0; i < timingCount; i++)
                        {
                            uint count = U32(timing.Data + 8 + i * 8, timing.End);
                            uint delta = U32(timing.Data + 12 + i * 8, timing.End);
                            ulong duration = (ulong)count * delta;
                            if (duration > ulong.MaxValue - ticks) throw new InvalidDataException("MP4 timing table overflows its duration.");
                            frames += count;
                            ticks += duration;
                        }
                        if (frames == 0 || ticks == 0) throw new InvalidDataException("Video has no timed frames.");
                        if (sampleCount != frames)
                            throw new InvalidDataException("MP4 sample count disagrees with its timing table.");
                        result.FrameCount = frames;
                        result.FrameRate = (double)frames * scale / ticks;
                        // Rotated tracks need a matching presentation transform, which
                        // VideoClip metadata cannot currently express in this profile.
                        Box tkhd = Required(trackBoxes, "tkhd");
                        Need(tkhd.Data, 1, tkhd.End);
                        if (bytes[tkhd.Data] > 1) throw new NotSupportedException("Unknown MP4 track header version.");
                        int matrix = tkhd.Data + (bytes[tkhd.Data] == 1 ? 52 : 40);
                        if (U32(matrix, tkhd.End) != 65536 || U32(matrix + 4, tkhd.End) != 0 ||
                            U32(matrix + 12, tkhd.End) != 0 || U32(matrix + 16, tkhd.End) != 65536)
                            throw new NotSupportedException("Rotated or transformed MP4 video tracks are not supported.");
                    }
                    else
                    {
                        if (entry.Type != "mp4a") throw new NotSupportedException("Only AAC audio tracks are supported.");
                        ushort soundVersion = U16(entry.Data + 8, entry.End);
                        if (soundVersion != 0) throw new NotSupportedException("Extended QuickTime audio entries are not supported.");
                        ushort channels = U16(entry.Data + 16, entry.End);
                        uint sampleRate = U32(entry.Data + 24, entry.End) >> 16;
                        Box esds = Required(Boxes(entry.Data + 28, entry.End), "esds");
                        ReadAacConfiguration(esds, ref channels, ref sampleRate);
                        if (channels == 0 || sampleRate == 0) throw new InvalidDataException("Invalid audio format.");
                        audio.Add(new VideoAudioTrack { Channels = channels, SampleRate = sampleRate, Language = Language(language) });
                    }
                }
                if (!foundVideo) throw new InvalidDataException("MP4 contains no video track.");
                if (audio.Count > ushort.MaxValue) throw new NotSupportedException("Too many audio tracks.");
                result.AudioTracks = audio.AsReadOnly();
                return result;
            }

            private uint ValidateSamples(List<Box> samples, List<Box> top)
            {
                Box[] sizes = samples.Where(box => box.Type == "stsz" || box.Type == "stz2").ToArray();
                if (sizes.Length != 1) throw new InvalidDataException("Expected one MP4 sample size table.");
                Box table = sizes[0];
                uint count = U32(table.Data + 8, table.End);
                if (count == 0 || count > int.MaxValue) throw new InvalidDataException("Invalid MP4 sample count.");
                int bits = table.Type == "stsz" ? 32 : (int)(U32(table.Data + 4, table.End) & 255);
                if (table.Type == "stz2" && bits != 4 && bits != 8 && bits != 16) throw new InvalidDataException("Invalid MP4 compact sample size.");
                uint fixedSize = table.Type == "stsz" ? U32(table.Data + 4, table.End) : 0;
                ulong required = fixedSize == 0 ? ((ulong)count * (uint)bits + 7) / 8 : 0;
                if (required > (ulong)(table.End - table.Data - 12)) throw new InvalidDataException("Truncated MP4 sample size table.");
                ulong dataSize = (ulong)fixedSize * count;
                if (fixedSize == 0)
                    for (int i = 0; i < count; i++)
                    {
                        int offset = table.Data + 12;
                        dataSize += bits == 32 ? U32(offset + i * 4, table.End) : bits == 16 ? U16(offset + i * 2, table.End) :
                            bits == 8 ? bytes[offset + i] : (uint)((bytes[offset + i / 2] >> (i % 2 == 0 ? 4 : 0)) & 15);
                    }
                ulong mediaSize = 0;
                foreach (Box box in top)
                    if (box.Type == "mdat") mediaSize += (uint)(box.End - box.Data);
                if (dataSize == 0 || dataSize > mediaSize) throw new InvalidDataException("MP4 samples exceed the media data.");
                Box[] offsets = samples.Where(box => box.Type == "stco" || box.Type == "co64").ToArray();
                if (offsets.Length != 1) throw new InvalidDataException("Expected one MP4 chunk offset table.");
                Box chunks = offsets[0];
                uint chunkCount = U32(chunks.Data + 4, chunks.End);
                int stride = chunks.Type == "co64" ? 8 : 4;
                if (chunkCount == 0 || chunkCount > (chunks.End - chunks.Data - 8) / stride)
                    throw new InvalidDataException("Invalid MP4 chunk offset table.");
                for (int i = 0; i < chunkCount; i++)
                {
                    int position = chunks.Data + 8 + i * stride;
                    ulong offset = stride == 8 ? ((ulong)U32(position, chunks.End) << 32) | U32(position + 4, chunks.End) : U32(position, chunks.End);
                    bool insideMedia = false;
                    foreach (Box box in top)
                        if (box.Type == "mdat" && offset >= (ulong)box.Data && offset < (ulong)box.End) { insideMedia = true; break; }
                    if (!insideMedia) throw new InvalidDataException("MP4 chunk points outside the media data.");
                }
                return count;
            }

            private void ReadAacConfiguration(Box esds, ref ushort channels, ref uint sampleRate)
            {
                // ES_Descriptor -> DecoderConfigDescriptor -> DecoderSpecificInfo.
                int cursor = esds.Data + 4;
                Box es = Descriptor(ref cursor, esds.End, 3);
                Need(es.Data, 3, es.End);
                int flags = bytes[es.Data + 2];
                cursor = es.Data + 3;
                if ((flags & 0x80) != 0) cursor += 2;
                if ((flags & 0x40) != 0) { Need(cursor, 1, es.End); cursor += 1 + bytes[cursor]; }
                if ((flags & 0x20) != 0) cursor += 2;
                Box decoder = Descriptor(ref cursor, es.End, 4);
                Need(decoder.Data, 13, decoder.End);
                if (bytes[decoder.Data] != 0x40) throw new NotSupportedException("Only MPEG-4 AAC audio is supported.");
                cursor = decoder.Data + 13;
                Box specific = Descriptor(ref cursor, decoder.End, 5);
                Need(specific.Data, 2, specific.End);
                int objectType = bytes[specific.Data] >> 3;
                int rateIndex = ((bytes[specific.Data] & 7) << 1) | (bytes[specific.Data + 1] >> 7);
                int channelConfig = (bytes[specific.Data + 1] >> 3) & 15;
                if (objectType != 2) throw new NotSupportedException("Only AAC-LC audio is supported.");
                uint[] rates = { 96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350 };
                if (rateIndex >= rates.Length || channelConfig == 0 || channelConfig > 7)
                    throw new NotSupportedException("Unsupported AAC sample rate or channel configuration.");
                sampleRate = rates[rateIndex];
                channels = (ushort)(channelConfig == 7 ? 8 : channelConfig);
            }

            private Box Descriptor(ref int cursor, int end, byte expectedTag)
            {
                Need(cursor, 1, end);
                if (bytes[cursor++] != expectedTag) throw new InvalidDataException("Invalid MPEG-4 audio descriptor.");
                int length = 0, read = 0;
                byte next;
                do
                {
                    Need(cursor, 1, end); next = bytes[cursor++];
                    if (++read > 4) throw new InvalidDataException("Invalid descriptor length.");
                    length = checked((length << 7) | (next & 127));
                } while ((next & 128) != 0);
                Need(cursor, length, end);
                Box box = new("", cursor, cursor + length);
                cursor += length;
                return box;
            }

            private List<Box> Boxes(int start, int end)
            {
                Need(start, 0, end);
                List<Box> result = new();
                for (int at = start; at < end;)
                {
                    uint size32 = U32(at, end);
                    string type = FourCC(at + 4, end);
                    int header = size32 == 1 ? 16 : 8;
                    ulong size = size32 == 1 ? ((ulong)U32(at + 8, end) << 32) | U32(at + 12, end) : size32;
                    if (size32 == 0) size = (ulong)(end - at);
                    if (size < (ulong)header || size > (ulong)(end - at)) throw new InvalidDataException("Invalid MP4 box bounds.");
                    int next = at + (int)size;
                    result.Add(new Box(type, at + header, next));
                    at = next;
                }
                return result;
            }
            private static Box Required(List<Box> boxes, string type)
            {
                Box[] found = boxes.Where(b => b.Type == type).ToArray();
                if (found.Length != 1) throw new InvalidDataException("Expected one MP4 '" + type + "' box.");
                return found[0];
            }
            private static string Language(ushort code)
            {
                char[] text = { (char)(((code >> 10) & 31) + 96), (char)(((code >> 5) & 31) + 96), (char)((code & 31) + 96) };
                return text.All(c => c >= 'a' && c <= 'z') ? new string(text) : "und";
            }
            private void Need(int at, int count, int end)
            {
                if (at < 0 || count < 0 || end > bytes.Length || at > end || count > end - at)
                    throw new InvalidDataException("Truncated MP4 data.");
            }
            private uint U32(int at, int end)
            { Need(at, 4, end); return ((uint)bytes[at] << 24) | ((uint)bytes[at + 1] << 16) | ((uint)bytes[at + 2] << 8) | bytes[at + 3]; }
            private ushort U16(int at, int end) { Need(at, 2, end); return (ushort)((bytes[at] << 8) | bytes[at + 1]); }
            private string FourCC(int at, int end) { Need(at, 4, end); return Encoding.ASCII.GetString(bytes, at, 4); }
        }
    }
}
