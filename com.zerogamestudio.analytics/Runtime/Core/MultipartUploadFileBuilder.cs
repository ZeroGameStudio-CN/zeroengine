using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace ZGS.Analytics
{
    /// <summary>
    /// Streams an RFC 7578 <c>multipart/form-data</c> request body into a disposable temporary
    /// file using a fixed 64 KiB copy buffer so legacy POST /upload never reads multi-megabyte
    /// feedback archives onto the managed heap via <c>File.ReadAllBytes</c> + <c>WWWForm</c>.
    /// Disposing deletes ONLY the temporary multipart envelope, never the original payload file.
    /// </summary>
    internal static class MultipartUploadFileBuilder
    {
        private const int CopyBufferBytes = 64 * 1024;

        internal sealed class PreparedMultipartFile : IDisposable
        {
            private string _tempFilePath;

            public string TempFilePath => _tempFilePath;
            public string Boundary { get; }
            public string ContentTypeHeader { get; }
            public long ContentLength { get; }

            internal PreparedMultipartFile(string tempFilePath, string boundary, long contentLength)
            {
                _tempFilePath = tempFilePath;
                Boundary = boundary;
                ContentTypeHeader = "multipart/form-data; boundary=" + boundary;
                ContentLength = contentLength;
            }

            public void Dispose()
            {
                string path = Interlocked.Exchange(ref _tempFilePath, null);
                if (string.IsNullOrEmpty(path))
                    return;

                try
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                catch
                {
                    // Best-effort temp multipart cleanup; never alters upload result or touches source payload.
                }
            }
        }

        internal static PreparedMultipartFile CreateFromFile(
            string sourceFilePath,
            string fileFieldName,
            string fileName,
            string fileContentType,
            IReadOnlyList<KeyValuePair<string, string>> formFields,
            string tempDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
                throw new FileNotFoundException("Multipart upload source file does not exist.", sourceFilePath);

            string targetDir = string.IsNullOrWhiteSpace(tempDirectory)
                ? Path.GetTempPath()
                : tempDirectory;
            Directory.CreateDirectory(targetDir);

            string boundary = "----ZGSFormBoundary" + Guid.NewGuid().ToString("N");
            string tempPath = Path.Combine(targetDir, "zgs-mp-" + Guid.NewGuid().ToString("N") + ".tmp");
            string safeFieldName = SanitizeHeaderToken(string.IsNullOrEmpty(fileFieldName) ? "file" : fileFieldName);
            string safeFileName = SanitizeHeaderToken(string.IsNullOrEmpty(fileName) ? "payload.bin" : fileName);
            string safeContentType = SanitizeContentType(string.IsNullOrEmpty(fileContentType) ? "application/octet-stream" : fileContentType);

            try
            {
                long totalLength;
                using (var src = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes))
                using (var dst = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferBytes))
                {
                    if (formFields != null)
                    {
                        for (int i = 0; i < formFields.Count; i++)
                        {
                            KeyValuePair<string, string> field = formFields[i];
                            if (string.IsNullOrEmpty(field.Key))
                                continue;
                            string safeKey = SanitizeHeaderToken(field.Key);
                            string fieldHeader =
                                "--" + boundary + "\r\n" +
                                "Content-Disposition: form-data; name=\"" + safeKey + "\"\r\n\r\n" +
                                (field.Value ?? string.Empty) + "\r\n";
                            byte[] headerBytes = Encoding.UTF8.GetBytes(fieldHeader);
                            dst.Write(headerBytes, 0, headerBytes.Length);
                        }
                    }

                    string filePartHeader =
                        "--" + boundary + "\r\n" +
                        "Content-Disposition: form-data; name=\"" + safeFieldName + "\"; filename=\"" + safeFileName + "\"\r\n" +
                        "Content-Type: " + safeContentType + "\r\n\r\n";
                    byte[] fileHeaderBytes = Encoding.UTF8.GetBytes(filePartHeader);
                    dst.Write(fileHeaderBytes, 0, fileHeaderBytes.Length);

                    byte[] buffer = new byte[CopyBufferBytes];
                    int read;
                    while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        dst.Write(buffer, 0, read);
                    }

                    byte[] footerBytes = Encoding.ASCII.GetBytes("\r\n--" + boundary + "--\r\n");
                    dst.Write(footerBytes, 0, footerBytes.Length);
                    dst.Flush();
                    totalLength = dst.Length;
                }

                return new PreparedMultipartFile(tempPath, boundary, totalLength);
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                }
                throw;
            }
        }

        private static string SanitizeHeaderToken(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "unknown";
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\r' || c == '\n' || c == '"' || c == '\\' || c < 0x20)
                    sb.Append('_');
                else
                    sb.Append(c);
            }
            return sb.Length > 0 ? sb.ToString() : "unknown";
        }

        private static string SanitizeContentType(string value)
        {
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\r' || c == '\n' || c < 0x20)
                    continue;
                sb.Append(c);
            }
            return sb.Length > 0 ? sb.ToString() : "application/octet-stream";
        }
    }
}
