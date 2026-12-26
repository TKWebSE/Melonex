using System;
using System.IO;
using System.Text;
using System.Threading;
using Dtm.Recording;

static class Tests
{
    static int checks;
    static readonly string dir = Path.Combine(Path.GetTempPath(), "rec-" + Guid.NewGuid().ToString("N"));
    static string PathFor(string name) { return Path.Combine(dir, name + ".wav"); }

    static void Check(bool ok)
    {
        if (!ok) throw new Exception("Assertion " + (checks + 1));
        checks++;
    }

    static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { checks++; return; }
        throw new Exception("Expected " + typeof(T));
    }

    static void Verify(string path, int channels, short[] pcm)
    {
        using (var reader = new BinaryReader(File.OpenRead(path)))
        {
            Check(reader.BaseStream.Length == 44 + pcm.Length * 2);
            Check(Encoding.ASCII.GetString(reader.ReadBytes(4)) == "RIFF");
            Check(reader.ReadInt32() == 36 + pcm.Length * 2);
            Check(Encoding.ASCII.GetString(reader.ReadBytes(8)) == "WAVEfmt ");
            Check(reader.ReadInt32() == 16 && reader.ReadInt16() == 1);
            Check(reader.ReadInt16() == channels && reader.ReadInt32() == 48000);
            Check(reader.ReadInt32() == 96000 * channels && reader.ReadInt16() == 2 * channels);
            Check(reader.ReadInt16() == 16 && Encoding.ASCII.GetString(reader.ReadBytes(4)) == "data");
            Check(reader.ReadInt32() == pcm.Length * 2);
            foreach (short sample in pcm) Check(reader.ReadInt16() == sample);
        }
    }

    static void Bad(short[] data, int frames, Result reason)
    {
        string path = PathFor("bad");
        using (var t = Take.Start(path, 2, 0, 2))
        {
            Check(t.Push(data, frames) == reason);
            Check(t.Stop() == reason && t.Frames == 0 && !File.Exists(path));
            Check(t.State == Phase.Failed && t.RecoveryPath == null);
        }
    }

    static void Main()
    {
        Directory.CreateDirectory(dir);
        string path = PathFor("take");
        Reject<ArgumentException>(() => Take.Start(path, 3, 0));
        Reject<ArgumentException>(() => Take.Start(path, 1, -1));
        Reject<ArgumentException>(() => Take.Start(path, 1, long.MaxValue));
        Reject<ArgumentException>(() => Take.Start(path, 1, 0, 262145));
        Reject<ArgumentException>(() => Take.Start(path + ".txt", 1, 0));
        Reject<DirectoryNotFoundException>(() => Take.Start(Path.Combine(dir, "missing", "x.wav"), 1, 0));
        Bad(null, 1, Result.Invalid);
        Bad(new short[1], 1, Result.Invalid);
        Bad(new short[2], 0, Result.Invalid);
        Bad(new short[2], int.MaxValue, Result.Invalid);
        Bad(new short[6], 3, Result.Full);
        using (var t = Take.Start(path, 1, 0))
            Check(t.Stop() == Result.Empty && !File.Exists(path));
        Check(Directory.GetFiles(dir).Length == 0);

        short[] input = { short.MinValue, short.MaxValue, 0, -1, 1, 2 };
        using (var t = Take.Start(path, 2, 123, 4))
        {
            IFrameSink sink = t;
            Check(t.State == Phase.Recording && sink.Push(input, 3) == Result.Accepted);
            Check(SpinWait.SpinUntil(() => t.BufferedFrames == 0, 5000));
            Check(sink.Push(input, 3) == Result.Accepted);
            input[0] = 10;
            Check(t.Stop() == Result.Saved && t.Stop(true) == Result.Saved);
            Check(t.State == Phase.Saved && t.EndFrame == 129 && t.BufferedFrames == 0);
            Check(sink.Push(input, 3) == Result.Closed);
            Verify(path, 2, new short[] { -32768, 32767, 0, -1, 1, 2, -32768, 32767, 0, -1, 1, 2 });
        }
        Reject<IOException>(() => Take.Start(path, 1, 0));
        File.Delete(path);

        foreach (Result reason in new [] { Result.Full, Result.InputLost, Result.Cancelled, Result.Limit, Result.Io })
        {
            using (var t = Take.Start(path, 1, reason == Result.Limit ? 86400L * Take.Rate - 1 : 0, 2))
            {
                Check(t.Push(input, 1) == Result.Accepted);
                if (reason == Result.Full) Check(t.Push(input, 3) == Result.Full);
                if (reason == Result.InputLost) t.InputLost();
                if (reason == Result.Limit) Check(t.Push(input, 1) == Result.Limit);
                if (reason == Result.Io) File.WriteAllText(path, "existing");
                Check(t.Stop(reason == Result.Cancelled) == reason);
                Check(t.Frames == 1 && t.State == Phase.Failed);
                if (reason == Result.Io)
                {
                    Check(t.IoError is IOException && File.ReadAllText(path) == "existing");
                    File.Delete(path);
                }
                else Check(!File.Exists(path));
                Verify(t.RecoveryPath, 1, new short[] { 10 });
                File.Delete(t.RecoveryPath);
            }
        }

        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        using (var t = new Take(path, 1, 0, 4, () => {
            entered.Set();
            if (!release.Wait(5000)) throw new TimeoutException();
        }))
        {
            try
            {
                Check(t.Push(input, 2) == Result.Accepted && entered.Wait(5000));
                Check(t.Push(input, 2) == Result.Accepted && t.BufferedFrames == 4);
                Check(t.Push(input, 1) == Result.Full && t.Frames == 4);
            }
            finally { release.Set(); }
            Check(t.Stop() == Result.Full && !File.Exists(path));
            Verify(t.RecoveryPath, 1, new short[] { 10, 32767, 10, 32767 });
            File.Delete(t.RecoveryPath);
        }

        int writes = 0;
        using (var t = new Take(path, 1, 0, 4, () => {
            if (++writes == 2) throw new IOException("Injected disk failure");
        }))
        {
            Check(t.Push(input, 2) == Result.Accepted);
            Check(SpinWait.SpinUntil(() => t.BufferedFrames == 0, 5000));
            Check(t.Push(input, 2) == Result.Accepted);
            Check(t.Stop() == Result.Io && t.IoError is IOException);
            Check(!File.Exists(path) && new FileInfo(t.RecoveryPath).Length == 48);
            File.Delete(t.RecoveryPath);
        }

        for (int i = 0; i < 20; i++)
        {
            using (var t = Take.Start(path, 1, i))
            {
                for (int j = 0; j < 100; j++) Check(t.Push(input, 6) == Result.Accepted);
                Check(t.Stop() == Result.Saved && t.Frames == 600);
                Check(new FileInfo(path).Length == 1244);
                File.Delete(path);
            }
        }
        Check(Directory.GetFiles(dir).Length == 0);
        Directory.Delete(dir);
        Console.WriteLine("PASS {0} synthetic checks", checks);
    }
}
