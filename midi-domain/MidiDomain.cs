using System;
using System.Collections.Generic;
using System.IO;

namespace Dtm.MidiDomain {
    public sealed class Note {
        public readonly int Pitch, Velocity, Channel, StartTick, Length;
        public int EndTick { get { return StartTick + Length; } }
        public Note(int pitch, int velocity, int startTick, int length, int channel = 0) {
            if (pitch < 0 || pitch > 127) throw new ArgumentOutOfRangeException("pitch");
            if (velocity < 1 || velocity > 127) throw new ArgumentOutOfRangeException("velocity");
            if (channel < 0 || channel > 15) throw new ArgumentOutOfRangeException("channel");
            if (startTick < 0 || length <= 0 || length > int.MaxValue - startTick)
                throw new ArgumentOutOfRangeException("length");
            Pitch = pitch; Velocity = velocity; StartTick = startTick; Length = length; Channel = channel;
        }
    }

    public sealed class TempoPoint {
        public readonly int Tick, MicrosecondsPerQuarter;
        public TempoPoint(int tick, int microsecondsPerQuarter) {
            if (tick < 0) throw new ArgumentOutOfRangeException("tick");
            if (microsecondsPerQuarter < 1 || microsecondsPerQuarter > 0xffffff)
                throw new ArgumentOutOfRangeException("microsecondsPerQuarter");
            Tick = tick; MicrosecondsPerQuarter = microsecondsPerQuarter;
        }
        public static TempoPoint FromBpm(int tick, decimal bpm) {
            if (bpm < 3m || bpm > 120000000m) throw new ArgumentOutOfRangeException("bpm");
            decimal us = decimal.Round(60000000m / bpm, 0, MidpointRounding.AwayFromZero);
            if (us < 1 || us > 0xffffff) throw new ArgumentOutOfRangeException("bpm");
            return new TempoPoint(tick, (int)us);
        }
    }

    public sealed class Meter {
        public readonly int Numerator, Denominator;
        public Meter(int numerator, int denominator) {
            if (numerator < 1 || numerator > 255) throw new ArgumentOutOfRangeException("numerator");
            if (denominator < 1 || denominator > 128 || (denominator & (denominator - 1)) != 0)
                throw new ArgumentOutOfRangeException("denominator");
            Numerator = numerator; Denominator = denominator;
        }
        public int TicksPerBar(int ppq) {
            if (ppq < 1 || ppq > 32767 || (ppq * 4) % Denominator != 0)
                throw new ArgumentOutOfRangeException("ppq");
            return ppq * 4 / Denominator * Numerator;
        }
    }

    public sealed class TempoMap {
        readonly TempoPoint[] points;
        readonly decimal[] frames;
        public readonly int Ppq, SampleRate;
        public TempoMap(int ppq, int sampleRate, IEnumerable<TempoPoint> tempo) {
            if (ppq < 1 || ppq > 32767) throw new ArgumentOutOfRangeException("ppq");
            if (sampleRate < 8000 || sampleRate > 384000) throw new ArgumentOutOfRangeException("sampleRate");
            if (tempo == null) throw new ArgumentNullException("tempo");
            var list = new List<TempoPoint>();
            foreach (var point in tempo) {
                if (point == null || list.Count >= 65536 ||
                    (list.Count == 0 ? point.Tick != 0 : point.Tick <= list[list.Count - 1].Tick))
                    throw new ArgumentException("Tempo points must be strictly increasing, starting at zero.");
                list.Add(point);
            }
            if (list.Count == 0) throw new ArgumentException("A tempo point at tick zero is required.");
            Ppq = ppq; SampleRate = sampleRate; points = list.ToArray(); frames = new decimal[points.Length];
            for (int i = 1; i < points.Length; i++)
                frames[i] = frames[i-1] + Duration(points[i].Tick - points[i-1].Tick, points[i-1]);
        }
        decimal Duration(int ticks, TempoPoint point) {
            return (decimal)ticks * point.MicrosecondsPerQuarter * SampleRate / (1000000m * Ppq);
        }
        int SegmentByTick(int tick) {
            int lo = 0, hi = points.Length;
            while (lo + 1 < hi) {
                int mid = lo + (hi - lo) / 2;
                if (points[mid].Tick <= tick) lo = mid; else hi = mid;
            }
            return lo;
        }
        public decimal ExactFrame(int tick) {
            if (tick < 0) throw new ArgumentOutOfRangeException("tick");
            int i = SegmentByTick(tick);
            return frames[i] + Duration(tick - points[i].Tick, points[i]);
        }
        public long TickToFrame(int tick) {
            return (long)decimal.Round(ExactFrame(tick), 0, MidpointRounding.AwayFromZero);
        }
        public int FrameToTick(long frame) {
            if (frame < 0 || frame > TickToFrame(int.MaxValue)) throw new ArgumentOutOfRangeException("frame");
            int lo = 0, hi = frames.Length;
            while (lo + 1 < hi) {
                int mid = lo + (hi - lo) / 2;
                if (frames[mid] <= frame) lo = mid; else hi = mid;
            }
            decimal tick = points[lo].Tick + ((decimal)frame - frames[lo]) * 1000000m * Ppq /
                ((decimal)points[lo].MicrosecondsPerQuarter * SampleRate);
            return (int)Math.Min(int.MaxValue, decimal.Round(tick, 0, MidpointRounding.AwayFromZero));
        }
        public TempoPoint[] GetPoints() { return (TempoPoint[])points.Clone(); }
    }

    public static class Grid {
        public static int QuantizeTick(int tick, int step) {
            if (tick < 0) throw new ArgumentOutOfRangeException("tick");
            if (step <= 0) throw new ArgumentOutOfRangeException("step");
            long rounded = ((long)tick + step / 2L) / step * step;
            if (rounded > int.MaxValue) throw new ArgumentOutOfRangeException("tick");
            return (int)rounded;
        }
        public static Note QuantizeStart(Note note, int step) {
            if (note == null) throw new ArgumentNullException("note");
            return new Note(note.Pitch, note.Velocity, QuantizeTick(note.StartTick, step), note.Length, note.Channel);
        }
    }

    // Standard MIDI file format 0 writer: PPQ timing, tempo map, initial meter and note events.
    // No filesystem API: callers own output path selection and saving.
    public static class SmfWriter {
        sealed class Event {
            public int Tick, Priority, Channel, Pitch;
            public byte[] Data;
        }
        static void U16(Stream s, int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
        static void U32(Stream s, int v) { U16(s, v >> 16); U16(s, v & 65535); }
        static void Bytes(Stream s, params byte[] data) { s.Write(data, 0, data.Length); }
        static void Vlq(Stream s, int v) {
            if (v < 0 || v > 0x0fffffff) throw new ArgumentOutOfRangeException("delta");
            var scratch = new byte[4]; int i = 3;
            scratch[i] = (byte)(v & 127);
            while ((v >>= 7) != 0) scratch[--i] = (byte)(128 | (v & 127));
            s.Write(scratch, i, 4-i);
        }
        public static byte[] Write(TempoMap tempo, Meter meter, IEnumerable<Note> notes) {
            if (tempo == null || meter == null || notes == null) throw new ArgumentNullException();
            meter.TicksPerBar(tempo.Ppq);
            var events = new List<Event>();
            foreach (var t in tempo.GetPoints()) {
                int us = t.MicrosecondsPerQuarter;
                events.Add(new Event { Tick = t.Tick, Priority = 0, Data = new byte[] {
                    0xff, 0x51, 3, (byte)(us >> 16), (byte)(us >> 8), (byte)us } });
            }
            int dd = 0;
            for (int n = meter.Denominator; n > 1; n >>= 1) dd++;
            events.Add(new Event { Tick = 0, Priority = 1, Data = new byte[] {
                0xff, 0x58, 4, (byte)meter.Numerator, (byte)dd, 24, 8 } });
            int count = 0;
            foreach (var n in notes) {
                if (n == null || ++count > 100000) throw new ArgumentException("Invalid note collection.");
                events.Add(new Event { Tick = n.StartTick, Priority = 3, Channel = n.Channel, Pitch = n.Pitch,
                    Data = new byte[] {(byte)(0x90 | n.Channel), (byte)n.Pitch, (byte)n.Velocity} });
                events.Add(new Event { Tick = n.EndTick, Priority = 2, Channel = n.Channel, Pitch = n.Pitch,
                    Data = new byte[] {(byte)(0x80 | n.Channel), (byte)n.Pitch, 0} });
            }
            events.Sort(delegate(Event a, Event b) {
                int c = a.Tick.CompareTo(b.Tick); if (c != 0) return c;
                c = a.Priority.CompareTo(b.Priority); if (c != 0) return c;
                c = a.Channel.CompareTo(b.Channel); return c != 0 ? c : a.Pitch.CompareTo(b.Pitch);
            });
            var active = new bool[16, 128];
            using (var track = new MemoryStream()) {
                int last = 0;
                foreach (var e in events) {
                    if (e.Priority == 3) {
                        if (active[e.Channel, e.Pitch]) throw new ArgumentException("Overlapping same-pitch/channel notes.");
                        active[e.Channel, e.Pitch] = true;
                    } else if (e.Priority == 2) active[e.Channel, e.Pitch] = false;
                    Vlq(track, e.Tick-last); Bytes(track,e.Data); last=e.Tick;
                }
                Bytes(track,0,0xff,0x2f,0);
                using (var file = new MemoryStream()) {
                    Bytes(file,77,84,104,100); U32(file,6); U16(file,0); U16(file,1); U16(file,tempo.Ppq);
                    Bytes(file,77,84,114,107); U32(file,(int)track.Length);
                    track.Position=0; track.CopyTo(file);
                    return file.ToArray();
                }
            }
        }
    }
}
