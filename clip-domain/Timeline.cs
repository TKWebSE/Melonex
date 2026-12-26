using System;
using System.Collections.Generic;

namespace Dtm.Editing
{
    public sealed class Clip
    {
        public const int MaxIdLength = 128;
        public const double MaxGain = 16;
        public readonly string Id, TrackId, SourceId;
        public readonly long Start, Offset, Length, SourceLength;
        public readonly double Gain;
        public readonly long FadeIn, FadeOut, EnvelopeStart, EnvelopeEnd;
        public long End { get { return Start + Length; } }

        internal static string Key(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException("Empty ID");
            if (value.Length > MaxIdLength) throw new ArgumentException("ID too long");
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
            if (Double.IsNaN(gain) || Double.IsInfinity(gain) || gain < 0 || gain > MaxGain)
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
        public const int MaxClips = 4096;
        public const int MaxHistory = 512;
        public long MaxEnd { get { return 86400L * SampleRate; } }

        private struct Change
        {
            public Clip Before, After, Right;
        }

        private readonly List<Change> undo = new List<Change>(MaxHistory);
        private readonly Stack<Change> redo = new Stack<Change>(MaxHistory);
        public int UndoCount { get { return undo.Count; } }
        public int RedoCount { get { return redo.Count; } }
        public long EvictedCount { get; private set; }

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

        private void Apply(Change change, bool reverse)
        {
            Clip remove = reverse ? change.After : change.Before;
            Clip insert = reverse ? change.Before : change.After;
            if (insert != null && insert.End > MaxEnd)
                throw new ArgumentOutOfRangeException("end");

            // Never publish a partial split, even on duplicate IDs.
            var next = new Dictionary<string, Clip>(current);
            if (remove != null) next.Remove(remove.Id);
            if (insert != null) next.Add(insert.Id, insert);
            if (change.Right != null)
            {
                if (reverse) next.Remove(change.Right.Id);
                else next.Add(change.Right.Id, change.Right);
            }
            if (next.Count > MaxClips) throw new ArgumentException("Clip limit exceeded");
            current = next;
        }

        private void Edit(Clip before, Clip after, Clip right = null)
        {
            var change = new Change { Before = before, After = after, Right = right };
            Apply(change, false);
            // Preallocated containers allow history updates without allocation.
            if (undo.Count == MaxHistory)
            {
                undo.RemoveAt(0);
                if (EvictedCount < long.MaxValue) EvictedCount++;
            }
            undo.Add(change);
            redo.Clear();
        }

        public void Add(Clip clip)
        {
            if (clip == null) throw new ArgumentNullException("clip");
            foreach (Clip other in current.Values)
                if (other.SourceId == clip.SourceId && other.SourceLength != clip.SourceLength)
                    throw new ArgumentException("Inconsistent source length");
            Edit(null, clip);
        }

        public void Delete(string id)
        {
            Edit(this[id], null);
        }

        public void Move(string id, string track, long start)
        {
            Edit(this[id], this[id].Place(id, track, start));
        }

        public void Duplicate(string id, string copyId, string track, long start)
        {
            Add(this[id].Place(copyId, track, start));
        }

        public void Trim(string id, long begin, long end)
        {
            Edit(this[id], this[id].Slice(id, begin, end));
        }

        public void Split(string id, long frame, string rightId)
        {
            Clip clip = this[id];
            Edit(clip, clip.Slice(id, clip.Start, frame), clip.Slice(rightId, frame, clip.End));
        }

        public void SetGain(string id, double gain)
        {
            Edit(this[id], this[id].WithGain(gain));
        }

        public void SetFades(string id, long input, long output)
        {
            Edit(this[id], this[id].WithFades(input, output));
        }

        public bool Undo()
        {
            if (undo.Count == 0) return false;
            int last = undo.Count - 1;
            Change change = undo[last];
            Apply(change, true);
            redo.Push(change);
            undo.RemoveAt(last);
            return true;
        }

        public bool Redo()
        {
            if (redo.Count == 0) return false;
            Apply(redo.Peek(), false);
            undo.Add(redo.Pop());
            return true;
        }
    }
}
