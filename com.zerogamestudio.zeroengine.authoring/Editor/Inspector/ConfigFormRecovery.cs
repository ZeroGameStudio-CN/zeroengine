using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace ZeroEngine.Inspector
{
    // Recovery only. Never retry an edit, the finalizer or Unity's save operation.
    internal static class ConfigFormRecovery
    {
        private const int Attempts = 6;

        internal static byte[] ReadAfterSave(string path)
        {
            try { return File.ReadAllBytes(path); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new IOException($"无法核对写入结果，未取得文件快照。请保留改动，核对 {path} 并重新导入。" +
                    $"{error.GetType().Name} 0x{error.HResult:X8} {error.Message}", error);
            }
        }

        internal static void Restore(string path, byte[] original, byte[] written, Func<bool> sameAsset,
            Action<string, string> replace = null)
        {
            if (original == null) throw new ArgumentNullException(nameof(original));
            if (sameAsset == null) throw new ArgumentNullException(nameof(sameAsset));
            string staging = FreshPath(path);
            replace ??= (source, destination) => File.Replace(source, destination, null);
            Exception last = null;
            bool installed = false, attempted = false;
            for (int attempt = 0; attempt < Attempts; attempt++)
            {
                try
                {
                    byte[] current = Read(path);
                    if (Matches(current, original))
                    {
                        if (!installed && Matches(Read(staging), original)) File.Delete(staging);
                        return;
                    }
                    // A missing target after the write or changed .meta must never
                    // cause restoration over a replacement asset.
                    if (written == null)
                    {
                        last = new InvalidOperationException("缺少写入完成时的文件快照，无法确认当前内容的来源。");
                        break;
                    }
                    if (installed || current == null || !Matches(current, written) || !sameAsset())
                    {
                        last = new InvalidOperationException("目标内容、身份或位置已变化。");
                        break;
                    }
                    if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                    {
                        last = new UnauthorizedAccessException("文件已变为只读。");
                        break;
                    }

                    // Never reuse a staging file whose bytes differ from the snapshot.
                    if (!File.Exists(staging)) WriteNew(staging, original);
                    if (!Matches(Read(staging), original))
                    {
                        last = new InvalidOperationException("恢复副本的内容已变化。");
                        staging = FreshPath(path);
                        break;
                    }
                    // Re-read on every attempt, including after the first temporary write.
                    if (!sameAsset() || !Matches(Read(path), written))
                    {
                        last = new InvalidOperationException("文件在恢复期间又有修改。");
                        break;
                    }
                    attempted = true;
                    replace(staging, path);
                    installed = true;
                    if (Matches(Read(path), original)) return;
                    last = new IOException("写回后未能核对原始字节。");
                    break;
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    last = error;
                    if (error is DirectoryNotFoundException) break;
                    if (attempt + 1 < Attempts) Thread.Sleep(5 << attempt);
                }
            }
            // Some file systems report an error after a successful replace.
            // Check the destination once more, even on the last attempt.
            bool restored = false;
            try { restored = Matches(Read(path), original); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { last = e; }
            if (restored)
            {
                try
                {
                    if (Matches(Read(staging), original)) File.Delete(staging);
                    return;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    throw new IOException($"原始内容已恢复到 {path}。请检查临时副本 {staging}。" +
                        $"{e.GetType().Name} 0x{e.HResult:X8} {e.Message}", e);
                }
            }

            string cause = last == null ? "未知错误" :
                $"{last.GetType().Name} 0x{last.HResult:X8} {last.Message}";
            try
            {
                if (File.Exists(staging) && !Matches(Read(staging), original))
                    staging = FreshPath(path);
                if (!File.Exists(staging)) WriteNew(staging, original);
                if (!Matches(Read(staging), original)) throw new IOException("恢复副本复读失败。");
            }
            catch (Exception backupError) when (backupError is IOException || backupError is UnauthorizedAccessException)
            {
                throw new IOException($"无法确认 {path} 的恢复副本。{cause}  {backupError.Message}", backupError);
            }
            string outcome = attempted ? "无法确认已恢复" : "未覆盖";
            throw new IOException($"{outcome} {path}。原始文件副本保存在 {staging}。{cause}", last);
        }

        private static string FreshPath(string path) => Path.Combine(Path.GetDirectoryName(path),
            $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

        private static byte[] Read(string path)
        {
            try { return File.ReadAllBytes(path); }
            catch (FileNotFoundException) { return null; }
        }

        private static bool Matches(byte[] current, byte[] expected) =>
            current != null && expected != null && current.SequenceEqual(expected);

        private static void WriteNew(string path, byte[] bytes)
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(bytes, 0, bytes.Length);
        }
    }
}
