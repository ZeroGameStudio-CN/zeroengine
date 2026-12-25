using System;
using System.Text;
using UnityEngine.Networking;
using UnityEngine.Scripting;

namespace ZeroEngine.PlayerRouting.Unity
{
    /// <summary>
    /// Streaming bounded DownloadHandlerScript that caps retained response bytes during
    /// ReceiveData so oversized or hostile responses abort immediately without buffering into RAM.
    /// </summary>
    [Preserve]
    public class BoundedByteDownloadHandler : DownloadHandlerScript
    {
        private static readonly UTF8Encoding StrictUtf8 =
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        private readonly int _maxBytes;
        private byte[] _storage;
        private int _written;

        public bool ExceededLimit { get; private set; }
        public int WrittenBytes => _written;
        public int MaxBytes => _maxBytes;

        public BoundedByteDownloadHandler(int maxBytes)
            : base(new byte[4096])
        {
            if (maxBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxBytes));
            }

            _maxBytes = maxBytes;
            _storage = new byte[Math.Min(4096, maxBytes)];
        }

        protected override bool ReceiveData(byte[] data, int dataLength)
        {
            if (data == null || dataLength <= 0)
            {
                return true;
            }

            if (ExceededLimit)
            {
                return false;
            }

            // Check exact remaining capacity before copying; never trust Content-Length.
            if (dataLength > _maxBytes - _written)
            {
                ExceededLimit = true;
                _written = 0;
                return false;
            }

            int needed = _written + dataLength;
            if (needed > _storage.Length)
            {
                int capacity = _storage.Length;
                while (capacity < needed)
                {
                    capacity = (int)Math.Min((long)_maxBytes, (long)capacity * 2L);
                }

                Array.Resize(ref _storage, capacity);
            }

            Buffer.BlockCopy(data, 0, _storage, _written, dataLength);
            _written = needed;
            return true;
        }

        protected override byte[] GetData()
        {
            return CopyBytes();
        }

        protected override string GetText()
        {
            return TryDecodeUtf8Strict(out string text) ? text : string.Empty;
        }

        public byte[] CopyBytes()
        {
            if (ExceededLimit || _written == 0)
            {
                return Array.Empty<byte>();
            }

            byte[] copy = new byte[_written];
            Buffer.BlockCopy(_storage, 0, copy, 0, _written);
            return copy;
        }

        public bool TryDecodeUtf8Strict(out string text)
        {
            text = string.Empty;
            if (ExceededLimit)
            {
                return false;
            }

            if (_written == 0)
            {
                return true;
            }

            try
            {
                text = StrictUtf8.GetString(_storage, 0, _written);
                return true;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }
    }
}
