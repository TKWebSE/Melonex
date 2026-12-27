using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Dtm.SynthDomain;

// One instance per playback/export. Construction and validation run off the
// audio thread. Slots index held notes for bounded seek reconstruction.
sealed class MidiRenderer {
    const int Voices=64;
    public const int Tail=480;
    readonly BasicSynth synth=new(48000,Voices,Waveform.Sine,5,10,.125);
    readonly float[] mono=new float[512];
    readonly record struct Command(long Frame,bool On,ScheduledNote Item);
    readonly Command[] commands;
    readonly List<ScheduledNote>[] slots=new List<ScheduledNote>[Voices];
    int next;
    float level=1,target=1;
    int ramp;
    public void InitializeLevel(bool muted) => level=target=muted?0:1;
    public int Active => synth.ActiveVoiceCount;
    // Note events that could not be applied. Written by the render thread only.
    int dropped;
    public int Dropped => Volatile.Read(ref dropped);
    // Keys whose latest note was dropped. Its release must not end another voice.
    readonly bool[] skipped=new bool[16*128];
    internal BasicSynth Synth => synth;

    public MidiRenderer(RenderSnapshot plan,int start) {
        commands=new Command[2*plan.Events.Length];
        var heldUntil=new long[16,128];
        int k=0;
        foreach(var item in plan.Events) {
            var note=item.Note;
            if(heldUntil[note.Channel,note.Pitch]>item.Start)
                throw new InvalidDataException("同一チャンネル・音高のノートが重なっています。");
            heldUntil[note.Channel,note.Pitch]=item.End;
            int i=0;
            while(i<Voices && slots[i]!=null && slots[i][^1].End+Tail>item.Start) i++;
            if(i==Voices) throw new InvalidDataException("余韻を含めて同時64音までです。");
            (slots[i]??=new()).Add(item);
            commands[k++]=new(item.Start,true,item);
            commands[k++]=new(item.End,false,item);
        }
        Array.Sort(commands,(a,b)=>a.Frame!=b.Frame ? a.Frame.CompareTo(b.Frame) :
            a.On!=b.On ? a.On.CompareTo(b.On) : a.Item.Id.CompareTo(b.Item.Id));
        Seek(start);
    }

    // The constructor already rejects plans that need more than 64 voices, so a
    // failure here is unexpected. It runs on the output thread, where an exception
    // would stop all audio: lose this one voice, count it and keep playing.
    // Offline export checks Dropped and still fails (Blocks.WritePcm).
    void Start(ScheduledNote item) {
        var n=item.Note;
        bool admitted=synth.NoteOn(n.Pitch,n.Velocity,n.Channel);
        skipped[n.Channel*128+n.Pitch]=!admitted;
        if(!admitted) Drop();
    }
    void Release(ScheduledNote item) {
        var n=item.Note;
        ref bool skip=ref skipped[n.Channel*128+n.Pitch];
        if(skip) skip=false; // counted at its start
        else if(!synth.NoteOff(n.Pitch,n.Channel)) Drop();
    }
    void Drop() => Volatile.Write(ref dropped,dropped+1);
    public void Stop() {
        synth.AllNotesOff();
        synth.Reset();
        next=commands.Length;
    }
    public void Seek(long frame) {
        synth.AllNotesOff();
        synth.Reset(frame);
        Array.Clear(skipped);
        int lo=0,hi=commands.Length;
        while(lo<hi) {
            int mid=(lo+hi)/2;
            if(commands[mid].Frame<frame) lo=mid+1; else hi=mid;
        }
        next=lo;
        // Chase held notes with a new attack. Do not chase old release tails.
        foreach(var slot in slots) {
            if(slot==null) break;
            lo=0; hi=slot.Count;
            while(lo<hi) {
                int mid=(lo+hi)/2;
                if(slot[mid].Start<frame) lo=mid+1; else hi=mid;
            }
            if(lo>0 && slot[lo-1].End>frame) Start(slot[lo-1]);
        }
        // Releases exactly on the seek boundary belong to the discarded state.
        while(next<commands.Length && commands[next].Frame==frame && !commands[next].On) next++;
    }

    public void Add(Span<float> stereo,int frames,bool muted) {
        float goal=muted?0:1;
        if(target!=goal) { target=goal; ramp=480; }
        int done=0;
        while(done<frames) {
            while(next<commands.Length && commands[next].Frame==synth.Position) {
                var command=commands[next++];
                if(command.On) Start(command.Item); else Release(command.Item);
            }
            int size=Math.Min(frames-done,mono.Length);
            if(next<commands.Length) size=(int)Math.Min(size,commands[next].Frame-synth.Position);
            synth.Render(mono,0,size);
            for(int i=0;i<size;i++) {
                int k=(done+i)*2;
                if(ramp>0) { level+=(target-level)/ramp; ramp--; }
                float value=mono[i]*level;
                stereo[k]+=value; stereo[k+1]+=value;
            }
            done+=size;
        }
    }
}
