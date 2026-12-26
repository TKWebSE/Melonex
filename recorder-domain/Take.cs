using System;
using System.IO;
using System.Text;
using System.Threading;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Checks")]

namespace Dtm.Recording
{
    public enum Result { None, Accepted, Closed, Full, Invalid, Limit, InputLost, Cancelled, Empty, Io, Saved }
    public enum Phase { Recording, Stopping, Failed, Saved }

    // One serial input callback per take. No control operations on that thread.
    public interface IFrameSink
    {
        Result Push(short[] interleaved, int frames);
        void InputLost();
    }

    public sealed class Take : IFrameSink, IDisposable
    {
        public const int Rate = 48000;
        public const int MaxBlock = 4096;
        public readonly int Channels, Capacity;
        public readonly long StartFrame, MaxFrames;
        public readonly string Destination;
        private readonly short[] ring;
        private readonly Thread worker;
        private readonly string temp;
        private readonly FileStream file;
        private long accepted, consumed;
        private readonly object control = new object();
        private int closing, busy, failure;
        private volatile bool saved;
        public Exception IoError { get; private set; }
        public string RecoveryPath { get; private set; }

        public long Frames { get { return Interlocked.Read(ref accepted); } }
        public long BufferedFrames { get { return Math.Max(0, Frames - Interlocked.Read(ref consumed)); } }
        public long EndFrame { get { return StartFrame + Frames; } }
        public Result Error { get { return (Result)Volatile.Read(ref failure); } }
        public Phase State
        {
            get
            {
                if (saved) return Phase.Saved;
                if (Error != Result.None) return Phase.Failed;
                return Volatile.Read(ref closing) == 0 ? Phase.Recording : Phase.Stopping;
            }
        }

        public static Take Start(string path, int channels, long startFrame, int capacity = 65536)
        {
            return new Take(path, channels, startFrame, capacity);
        }

        // Internal test seam for a stalled or failing disk. Only the worker invokes it.
        private readonly Action beforeWrite;
        internal Take(string path, int channels, long startFrame, int capacity, Action beforeWrite = null)
        {
            if (channels != 1 && channels != 2) throw new ArgumentOutOfRangeException("channels");
            if (capacity < 1 || capacity > 262144) throw new ArgumentOutOfRangeException("capacity");
            if (startFrame < 0 || startFrame >= 86400L * Rate) throw new ArgumentOutOfRangeException("startFrame");
            Destination = Path.GetFullPath(path);
            if (!String.Equals(Path.GetExtension(Destination), ".wav", StringComparison.OrdinalIgnoreCase)
                || Destination.IndexOf(':', 2) >= 0 || Destination.StartsWith(@"\\"))
                throw new ArgumentException("Use a local WAV path");
            if (File.Exists(Destination) || Directory.Exists(Destination)) throw new IOException("Destination exists");
            this.beforeWrite = beforeWrite;
            Channels = channels;
            Capacity = capacity;
            StartFrame = startFrame;
            MaxFrames = Math.Min(86400L * Rate - startFrame, (Int32.MaxValue - 44) / (2 * channels));
            ring = new short[capacity * channels];
            temp = Path.Combine(Path.GetDirectoryName(Destination), Guid.NewGuid().ToString("N") + ".tmp");
            worker = new Thread(WriteLoop) { IsBackground = true };
            file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try { worker.Start(); }
            catch
            {
                file.Dispose();
                File.Delete(temp);
                throw;
            }
        }

        private Result Fail(Result reason)
        {
            Interlocked.CompareExchange(ref failure, (int)reason, 0);
            Interlocked.Exchange(ref closing, 1);
            return Error;
        }

        public Result Push(short[] data, int frames)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return Result.Closed;
            try
            {
                if (Volatile.Read(ref closing) != 0) return Result.Closed;
                if (frames <= 0 || frames > MaxBlock || data == null || data.Length < frames * Channels)
                    return Fail(Result.Invalid);
                long at = Frames;
                if (frames > MaxFrames - at) return Fail(Result.Limit);
                if (frames > Capacity - (at - Interlocked.Read(ref consumed))) return Fail(Result.Full);
                int pos = (int)(at % Capacity);
                int first = Math.Min(frames, Capacity - pos) * Channels;
                Array.Copy(data, 0, ring, pos * Channels, first);
                Array.Copy(data, first, ring, 0, frames * Channels - first);
                Interlocked.Exchange(ref accepted, at + frames);
                return Result.Accepted;
            }
            finally { Volatile.Write(ref busy, 0); }
        }

        public void InputLost()
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
            try { if (Volatile.Read(ref closing) == 0) Fail(Result.InputLost); }
            finally { Volatile.Write(ref busy, 0); }
        }

        // Control thread only. Closing seals the producer before the last drain.
        public Result Stop(bool cancel = false)
        {
            lock (control)
            {
                if (cancel && Volatile.Read(ref closing) == 0) Fail(Result.Cancelled);
                Interlocked.Exchange(ref closing, 1);
            }
            worker.Join();
            return saved ? Result.Saved : Error;
        }

        public void Dispose() { Stop(true); }

        private void Header(int bytes)
        {
            file.Position = 0;
            using (var w = new BinaryWriter(file, Encoding.ASCII, true))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + bytes);
                w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(16);
                w.Write((short)1);
                w.Write((short)Channels);
                w.Write(Rate);
                w.Write(Rate * Channels * 2);
                w.Write((short)(Channels * 2));
                w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(bytes);
            }
        }

        private void Drain()
        {
            byte[] buffer = new byte[MaxBlock * Channels * 2];
            Header(0);
            long read = 0;
            bool sealedInput = false;
            while (true)
            {
                if (!sealedInput && Volatile.Read(ref closing) != 0)
                    sealedInput = Interlocked.CompareExchange(ref busy, 2, 0) == 0;
                long pending = Frames - read;
                if (pending == 0)
                {
                    if (sealedInput) break;
                    Thread.Sleep(1);
                    continue;
                }
                int pos = (int)(read % Capacity);
                int count = (int)Math.Min(pending, Math.Min(MaxBlock, Capacity - pos));
                int bytes = count * Channels * 2;
                Buffer.BlockCopy(ring, pos * Channels * 2, buffer, 0, bytes);
                if (beforeWrite != null) beforeWrite();
                file.Write(buffer, 0, bytes);
                read += count;
                Interlocked.Exchange(ref consumed, read);
            }
            if (read == 0) Fail(Result.Empty);
            Header((int)(read * Channels * 2));
            file.Flush(true);
        }

        private void WriteLoop()
        {
            try
            {
                using (file) Drain();
                if (Error == Result.None)
                {
                    File.Move(temp, Destination);
                    saved = true;
                }
                else if (Frames == 0) File.Delete(temp);
                else RecoveryPath = temp;
            }
            catch (Exception ex)
            {
                IoError = ex;
                Fail(Result.Io);
                RecoveryPath = temp;
            }
        }
    }
}
