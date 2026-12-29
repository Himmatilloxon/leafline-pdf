using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Leafline.Core.Cos
{
    /// <summary>
    /// The working bytes of a document: the original file (never modified), an append-only edit log and a small
    /// in-memory tail with the current cross reference. Thread safe.
    /// </summary>
    internal sealed class ByteStore : IDisposable
    {
        private const int InMemoryLimit = 4 << 20, LogInMemoryLimit = 1 << 20;
        private readonly object _lock = new object();
        private byte[] _baseBytes;          // small documents
        private FileStream _baseFile;       // large ones: shared for reading and deletion, so Save can replace the file
        private readonly long _baseLength;
        private Stream _log;
        private long _logLength;
        private byte[] _tail = new byte[0];
        private byte[] _buffer; private long _bufferPos = -1; private int _bufferLen;   // read-ahead for the base file

        public ByteStore(byte[] bytes) { _baseBytes = bytes; _baseLength = bytes.Length; }

        private ByteStore(FileStream file) { _baseFile = file; _baseLength = file.Length; }

        public static ByteStore OpenFile(string path)
        {
            FileStream f;
            bool copy = false;
            try { f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.RandomAccess); }
            catch (IOException e) when (!(e is FileNotFoundException) && !(e is DirectoryNotFoundException))
            {
                // Another program holds it open for writing: work on a private copy.
                f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                copy = true;
            }
            try
            {
                if (f.Length > int.MaxValue) throw new PdfOpenException(PdfOpenError.Unsupported, "Files larger than 2 GB are not supported.");
                if (f.Length <= InMemoryLimit)
                {
                    var b = new byte[f.Length];
                    int n = 0, r;
                    while (n < b.Length && (r = f.Read(b, n, b.Length - n)) > 0) n += r;
                    if (n < b.Length) Array.Resize(ref b, n);
                    f.Dispose();
                    return new ByteStore(b);
                }
                if (copy)
                {
                    var t = TempFile.Create();
                    f.CopyTo(t);
                    f.Dispose();
                    return new ByteStore(t);
                }
                return new ByteStore(f);
            }
            catch { f.Dispose(); throw; }
        }

        /// <summary>Takes ownership of a temporary stream produced by the engine.</summary>
        public static ByteStore FromTemp(Stream s)
        {
            if (s is FileStream fs) { fs.Flush(); return new ByteStore(fs); }
            return new ByteStore(((MemoryStream)s).ToArray());
        }

        public long BaseLength => _baseLength;
        public long LogEnd { get { lock (_lock) return _baseLength + _logLength; } }
        public long Length { get { lock (_lock) return _baseLength + _logLength + _tail.Length; } }

        public void SetTail(byte[] tail) { lock (_lock) _tail = tail ?? new byte[0]; }

        /// <summary>Appends to the edit log and returns the absolute position.</summary>
        public long Append(byte[] data, int count)
        {
            lock (_lock)
            {
                if (_log == null) _log = new MemoryStream();
                if (_log is MemoryStream && _logLength + count > LogInMemoryLimit)
                {
                    var t = TempFile.Create();
                    _log.Position = 0; _log.CopyTo(t); _log = t;
                }
                if (_baseLength + _logLength + count > int.MaxValue - 1000) throw new PdfException("The document has become too large to edit.");
                _log.Position = _logLength;
                _log.Write(data, 0, count);
                long at = _baseLength + _logLength;
                _logLength += count;
                return at;
            }
        }

        public int Read(long pos, byte[] buf, int off, int count)
        {
            lock (_lock)
            {
                int total = 0;
                while (count > 0)
                {
                    int n;
                    if (pos < 0) return total;
                    if (pos < _baseLength) n = ReadBase(pos, buf, off, (int)Math.Min(count, _baseLength - pos));
                    else if (pos < _baseLength + _logLength)
                    {
                        _log.Position = pos - _baseLength;
                        n = _log.Read(buf, off, (int)Math.Min(count, _baseLength + _logLength - pos));
                    }
                    else
                    {
                        long p = pos - _baseLength - _logLength;
                        if (p >= _tail.Length) return total;
                        n = (int)Math.Min(count, _tail.Length - p);
                        Buffer.BlockCopy(_tail, (int)p, buf, off, n);
                    }
                    if (n <= 0) return total;
                    pos += n; off += n; count -= n; total += n;
                }
                return total;
            }
        }

        private int ReadBase(long pos, byte[] buf, int off, int count)
        {
            if (_baseBytes != null) { Buffer.BlockCopy(_baseBytes, (int)pos, buf, off, count); return count; }
            if (count >= 32768) { _baseFile.Position = pos; return _baseFile.Read(buf, off, count); }
            if (_buffer == null) _buffer = new byte[32768];
            if (pos < _bufferPos || pos >= _bufferPos + _bufferLen || _bufferPos < 0)
            {
                _bufferPos = pos & ~4095L;
                _baseFile.Position = _bufferPos;
                _bufferLen = _baseFile.Read(_buffer, 0, _buffer.Length);
            }
            int n = (int)Math.Min(count, _bufferPos + _bufferLen - pos);
            if (n <= 0) return 0;
            Buffer.BlockCopy(_buffer, (int)(pos - _bufferPos), buf, off, n);
            return n;
        }

        private byte[] _native;
        public bool ReadNative(long pos, IntPtr dest, int size)
        {
            if (size < 0) return false;
            lock (_lock)
            {
                if (_native == null) _native = new byte[65536];
                while (size > 0)
                {
                    int n = Read(pos, _native, 0, Math.Min(size, _native.Length));
                    if (n <= 0) return false;
                    Marshal.Copy(_native, 0, dest, n);
                    pos += n; dest += n; size -= n;
                }
                return true;
            }
        }

        public byte[] ReadBytes(long pos, int count)
        {
            var b = new byte[count];
            int n = Read(pos, b, 0, count);
            if (n < count) Array.Resize(ref b, n);
            return b;
        }

        public void CopyTo(long pos, long count, Stream dest)
        {
            var b = new byte[81920];
            while (count > 0)
            {
                int n = Read(pos, b, 0, (int)Math.Min(count, b.Length));
                if (n <= 0) throw new PdfException("The document could not be read completely.");
                dest.Write(b, 0, n);
                pos += n; count -= n;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _baseFile?.Dispose(); _baseFile = null; _baseBytes = _baseBytes == null ? null : new byte[0];
                _log?.Dispose(); _log = null; _logLength = 0; _tail = new byte[0];
            }
        }
    }

    internal static class TempFile
    {
        /// <summary>Private temporary file that Windows deletes when the handle closes, even after a crash.</summary>
        public static FileStream Create()
        {
            var dir = Path.Combine(Path.GetTempPath(), "Leafline");
            Directory.CreateDirectory(dir);
            return new FileStream(Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                65536, FileOptions.DeleteOnClose);
        }
    }
}
