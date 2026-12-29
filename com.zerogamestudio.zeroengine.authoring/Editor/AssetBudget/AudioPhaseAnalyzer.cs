using System;
using System.IO;
using System.Text;

namespace ZeroEngine.AssetBudget
{
    /// <summary>
    /// Pure RIFF/WAVE 16-bit stereo PCM mono-downmix phase cancellation analyzer (zero Unity dependency).
    /// </summary>
    public static class AudioPhaseAnalyzer
    {
        /// <summary>
        /// Computes energy loss in dB when collapsing a 16-bit stereo PCM WAV to mono:
        /// 20 * log10(max(rmsL, rmsR) / rmsMono). Values above 2.5 dB indicate destructive phase cancellation.
        /// Returns null for missing, non-WAV, non-16-bit-PCM, mono, or empty files.
        /// </summary>
        public static float? MeasureWavMonoPhaseLossDb(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                return null;

            try
            {
                using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: false);
                if (fs.Length < 44)
                    return null;

                string riff = new string(br.ReadChars(4));
                br.ReadUInt32(); // file size - 8
                string wave = new string(br.ReadChars(4));
                if (!string.Equals(riff, "RIFF", StringComparison.Ordinal) ||
                    !string.Equals(wave, "WAVE", StringComparison.Ordinal))
                    return null;

                ushort audioFormat = 0;
                ushort channels = 0;
                ushort bitsPerSample = 0;
                long dataOffset = -1;
                uint dataSize = 0;

                while (fs.Position + 8 <= fs.Length)
                {
                    string chunkId = new string(br.ReadChars(4));
                    uint chunkSize = br.ReadUInt32();
                    long chunkStart = fs.Position;

                    if (string.Equals(chunkId, "fmt ", StringComparison.Ordinal) && chunkSize >= 16)
                    {
                        audioFormat = br.ReadUInt16();
                        channels = br.ReadUInt16();
                        br.ReadUInt32(); // sample rate
                        br.ReadUInt32(); // byte rate
                        br.ReadUInt16(); // block align
                        bitsPerSample = br.ReadUInt16();
                    }
                    else if (string.Equals(chunkId, "data", StringComparison.Ordinal))
                    {
                        dataOffset = chunkStart;
                        dataSize = chunkSize;
                        break;
                    }

                    long next = chunkStart + chunkSize + (chunkSize & 1u);
                    if (next <= chunkStart || next > fs.Length)
                        break;
                    fs.Position = next;
                }

                if (audioFormat != 1 || channels != 2 || bitsPerSample != 16 || dataOffset < 0 || dataSize < 4)
                    return null;

                fs.Position = dataOffset;
                long readableBytes = Math.Min((long)dataSize, fs.Length - dataOffset);
                long frameCount = readableBytes / 4L;
                if (frameCount <= 0)
                    return null;

                byte[] buffer = new byte[Math.Min(65536L, frameCount * 4L)];
                double sumL2 = 0.0;
                double sumR2 = 0.0;
                double sumM2 = 0.0;
                long processed = 0;

                while (processed < frameCount)
                {
                    int wantFrames = (int)Math.Min(frameCount - processed, buffer.Length / 4);
                    int gotBytes = fs.Read(buffer, 0, wantFrames * 4);
                    int gotFrames = gotBytes / 4;
                    if (gotFrames <= 0)
                        break;

                    for (int i = 0; i < gotFrames; i++)
                    {
                        int off = i * 4;
                        short ls = (short)(buffer[off] | (buffer[off + 1] << 8));
                        short rs = (short)(buffer[off + 2] | (buffer[off + 3] << 8));
                        double l = ls / 32768.0;
                        double r = rs / 32768.0;
                        double m = 0.5 * (l + r);
                        sumL2 += l * l;
                        sumR2 += r * r;
                        sumM2 += m * m;
                    }
                    processed += gotFrames;
                }

                if (processed <= 0)
                    return null;

                double rmsRef = Math.Sqrt(Math.Max(sumL2, sumR2) / processed);
                double rmsMono = Math.Sqrt(sumM2 / processed);
                if (rmsRef < 1e-6)
                    return 0f;
                if (rmsMono < 1e-9)
                    return 99f;

                double lossDb = 20.0 * Math.Log10(rmsRef / rmsMono);
                return (float)Math.Round(Math.Max(0.0, lossDb), 2);
            }
            catch
            {
                return null;
            }
        }
    }
}
