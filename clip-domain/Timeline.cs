using System;
using System.Collections.Generic;

namespace Dtm.Editing
{
    public sealed class Clip
    {
        public readonly string Id, TrackId, SourceId;
        public readonly long Start, Offset, Length, SourceLength;
        public readonly double Gain;
        public readonly long FadeIn, FadeOut, EnvelopeStart, EnvelopeEnd;
        public long End { get { return Start + Length; } }

        internal static string Key(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException("Empty ID");
            return value;
        }

        public Clip(string id, string track, string source, long sourceLength,
                    long start, long offset, long length)
        {
            Id = Key(id);
            TrackId = Key(track);
            SourceId = Key(source);
            if (length <= 0 || start < 0 || offset < 0 || sourceLength < length ||
                offset > sourceLength - length || start > long.MaxValue - length)
                throw new ArgumentOutOfRangeException("range");
            Start = start;
            Offset = EnvelopeStart = offset;
            Length = length;
            SourceLength = sourceLength;
            EnvelopeEnd = offset + length;
            Gain = 1;
        }

        private Clip(Clip original, string id, string track, long start, long offset, long length)
            : this(id, track, original.SourceId, original.SourceLength, start, offset, length)
        {
            Gain = original.Gain;
            EnvelopeStart = original.EnvelopeStart;
            EnvelopeEnd = original.EnvelopeEnd;
            FadeIn = original.FadeIn;
            FadeOut = original.FadeOut;
        }

        internal Clip Place(string id, string track, long start)
        {
            return new Clip(this, id, track, start, Offset, Length);
        }

        internal Clip Slice(string id, long begin, long end)
        {
            if (begin < Start || end > End || begin >= end)
                throw new ArgumentOutOfRangeException("slice");
            return new Clip(this, id, TrackId, begin, Offset + (begin - Start), end - begin);
        }

        private Clip(Clip original, double gain, long? fadeIn, long fadeOut)
            : this(original, original.Id, original.TrackId, original.Start, original.Offset, original.Length)
        {
            if (Double.IsNaN(gain) || Double.IsInfinity(gain) || gain < 0)
                throw new ArgumentOutOfRangeException("gain");
            Gain = gain;
            if (!fadeIn.HasValue) return;
            if (fadeIn.Value < 0 || fadeOut < 0 || fadeIn.Value > Length - fadeOut)
                throw new ArgumentOutOfRangeException("fades");
            EnvelopeStart = Offset;
            EnvelopeEnd = Offset + Length;
            FadeIn = fadeIn.Value;
            FadeOut = fadeOut;
        }

        internal Clip WithGain(double gain) { return new Clip(this, gain, null, 0); }
        internal Clip WithFades(long input, long output) { return new Clip(this, Gain, input, output); }

        public double GainAt(long frame)
        {
            if (frame < Start || frame >= End) return 0;
            long sourceFrame = Offset + (frame - Start);
            long left = sourceFrame - EnvelopeStart;
            long right = EnvelopeEnd - 1 - sourceFrame;
            if (left < FadeIn) return Gain * ((double)left / FadeIn);
            if (right < FadeOut) return Gain * ((double)right / FadeOut);
            return Gain;
        }
    }

    // Single editor thread. Each edit publishes one complete snapshot.
    public sealed class Timeline
    {
        public readonly int SampleRate;
        private Dictionary<string, Clip> current = new Dictionary<string, Clip>();
        private readonly Stack<Dictionary<string, Clip>> undo = new Stack<Dictionary<string, Clip>>();
        private readonly Stack<Dictionary<string, Clip>> redo = new Stack<Dictionary<string, Clip>>();

        public Timeline(int sampleRate)
        {
            if (sampleRate <= 0) throw new ArgumentOutOfRangeException("sampleRate");
            SampleRate = sampleRate;
        }

        public decimal Seconds(long frame)
        {
            if (frame < 0) throw new ArgumentOutOfRangeException("frame");
            return (decimal)frame / SampleRate;
        }

        public long Length
        {
            get
            {
                long end = 0;
                foreach (Clip clip in current.Values) end = Math.Max(end, clip.End);
                return end;
            }
        }

        public Clip this[string id] { get { return current[Clip.Key(id)]; } }
        public IEnumerable<Clip> Clips { get { return current.Values; } }

        private void Edit(Action<Dictionary<string, Clip>> change)
        {
            var next = new Dictionary<string, Clip>(current);
            change(next);
            undo.Push(current);
            current = next;
            redo.Clear();
        }

        public void Add(Clip clip)
        {
            if (clip == null) throw new ArgumentNullException("clip");
            foreach (Clip other in current.Values)
                if (other.SourceId == clip.SourceId && other.SourceLength != clip.SourceLength)
                    throw new ArgumentException("Inconsistent source length");
            Edit(next => next.Add(clip.Id, clip));
        }

        public void Delete(string id)
        {
            Edit(next => { if (!next.Remove(Clip.Key(id))) throw new KeyNotFoundException(); });
        }

        public void Move(string id, string track, long start)
        {
            Edit(next => next[id] = this[id].Place(id, track, start));
        }

        public void Duplicate(string id, string copyId, string track, long start)
        {
            Add(this[id].Place(copyId, track, start));
        }

        public void Trim(string id, long begin, long end)
        {
            Edit(next => next[id] = this[id].Slice(id, begin, end));
        }

        public void Split(string id, long frame, string rightId)
        {
            Clip clip = this[id];
            Edit(next => {
                next[id] = clip.Slice(id, clip.Start, frame);
                next.Add(rightId, clip.Slice(rightId, frame, clip.End));
            });
        }

        public void SetGain(string id, double gain)
        {
            Edit(next => next[id] = this[id].WithGain(gain));
        }

        public void SetFades(string id, long input, long output)
        {
            Edit(next => next[id] = this[id].WithFades(input, output));
        }

        private bool Restore(Stack<Dictionary<string, Clip>> from, Stack<Dictionary<string, Clip>> to)
        {
            if (from.Count == 0) return false;
            to.Push(current);
            current = from.Pop();
            return true;
        }

        public bool Undo() { return Restore(undo, redo); }
        public bool Redo() { return Restore(redo, undo); }
    }
}
