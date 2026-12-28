using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SuperDestroyer
{
    // Actual CE contacts post the four recorded branches of event145749315.
    // Its3/2/3/4 limits and old/new discard flags are retained. One positional
    // native source per pass carries the bounded mix; this is not a Wwise/HDR
    // reimplementation. Global random history, per-call limits and equal-priority
    // oldest stealing are explicit adaptations. The approved gun is independent.
    public static class EagleImpactAudio
    {
        public const int Rate = 48000, CapacitySeconds = 48, MaxSources = 8, MaxContacts = 60;
        public const int EventId = 145749315, DeclickSamples = 64;
        public const float CommonGainDb = -7.515164962102037f;
        const int MaxLeafSamples = Rate * 8, EvidenceLimit = 8192, GroupLimit = 128;
        public const int RenderAheadSamples = Rate / 2;
        sealed class Branch
        {
            public int id, limit, avoid;
            public bool killNewest;
            public int[] media;
            public float[] db;
            public readonly Queue<int> history = new Queue<int>();
        }
        static readonly Branch[] branches = {
            new Branch { id=382519634, limit=3, avoid=1,
                media=new[]{994751188,985189383,582814214,421700486,426359718,355282238,970158346},
                db=new[]{-9f,-8.5f,-8f,-9.5f,-8.5f,-8f,-9f} },
            new Branch { id=318769138, limit=2, avoid=1,
                media=new[]{687730834,771321964,796169200}, db=new[]{-1f,-1f,0f} },
            new Branch { id=860413337, limit=3, avoid=1,
                media=new[]{882726017,604679382,607265566,597169891,111371003,803339689,636906521},
                db=new[]{-14f,-14f,-14.5f,-14f,-14f,-14f,-14f} },
            new Branch { id=309598448, limit=4, avoid=5, killNewest=true,
                media=new[]{752863576,532759634,285230333,986244629,403499215,151675044,309165908,452679955,
                    434451181,363702037,435364136,270823106,587169896,889965969,703219666,1040910398},
                db=new float[16] }
        };
        internal sealed class Admission { internal Voice voice; }
        internal sealed class Grain
        {
            public int branch, media, offset, end;
            public int killAt = -1;
            public float gain;
            public float[] pcm;
        }
        internal sealed class Voice
        {
            public int call, contacts, lastCursor, lastEnd, lastFrame=-1, renderedUntil;
            public float lastAt=-1, peak, outputPeak;
            public bool retired;
            public Game game;
            public Map map;
            public AudioClip clip;
            public SampleOneShot sample;
            public AudioSource source;
            public readonly List<Grain> grains = new List<Grain>();
            public float[] write = new float[RenderAheadSamples];
        }
        sealed class Group
        {
            public int call, contacts, discarded, stolen;
            public readonly int[] admitted = new int[4], maxActive = new int[4];
        }
        public sealed class Observation
        {
            public string stage, reason;
            public int call, branch, media, offset, end, stemSamples, active, limit, contacts, source, cursor, lastEnd, tick, frame;
            public float realtime, outputPeak;
            public bool playing;
        }
        public sealed class Performance
        {
            public string operation;
            public int call, tick, frame, samples, grains;
            public double milliseconds;
        }
        static readonly Dictionary<int,float[]> pcm = new Dictionary<int,float[]>();
        static readonly Dictionary<int,Group> groups = new Dictionary<int,Group>();
        static readonly List<Voice> voices = new List<Voice>();
        static readonly List<Observation> evidence = new List<Observation>();
        static readonly List<Performance> performance = new List<Performance>();
        static readonly float[] output = new float[256];
        static readonly System.Reflection.FieldInfo NativeSamples = AccessTools.Field(typeof(SampleOneShotManager), "samples");
        // Private RNG must not change Verse.Rand/CE's gameplay trajectory stream.
        static uint random = 0x8d317ba5;
        static bool preloading;
        static int contactReadMisses;
        public static IReadOnlyList<Observation> Events => evidence;
        public static int ActiveCount => voices.Count;
        public static IReadOnlyList<Performance> Timings => performance;
        public static int PreloadedLeafCount=>pcm.Count;
        public static int ContactReadMisses=>contactReadMisses;
        public static object Snapshot() => new {
            eventId=EventId, sampleRate=Rate, commonGainDb=CommonGainDb,
            policy="four recorded branches per actual CE contact; per-call3/2/3/4; old/old/old/new discard; global avoid-repeat1/1/1/5",
            adaptations="mono positional mix; equal-priority oldest; DSP guard plus64-sample declick on stolen tails; no HDR/RTPC emulation",
            limits=branches.Select(b=>new { container=b.id, maximum=b.limit, discardNewest=b.killNewest, avoidRepeat=b.avoid }).ToArray(),
            activeSources=voices.Count, maxSources=MaxSources, maxContacts=MaxContacts, renderAheadSamples=RenderAheadSamples,
            preloadedLeaves=pcm.Count,contactReadMisses,
            performance=NativeRun.Active ? performance.ToArray():Array.Empty<Performance>(),
            calls=groups.Values.Select(g=>new { call=g.call, contacts=g.contacts, branchAdmissions=g.admitted,
                branchMaxActive=g.maxActive, discardedNewest=g.discarded, stolenOldest=g.stolen }).ToArray(),
            sources=voices.Select(v=>new { call=v.call, source=v.source==null ? -1:v.source.GetInstanceID(),
                clip=v.clip?.name, cursor=v.source==null ? v.lastCursor:v.source.PlaybackFrame(),
                lastEnd=v.lastEnd, owned=Owned(v), playing=v.source!=null&&v.source.isPlaying,
                activeGrains=v.grains.Select(g=>new { branch=branches[g.branch].id,media=g.media,offset=g.offset,end=g.end }).ToArray() }).ToArray(),
            events=NativeRun.Active ? evidence.ToArray():Array.Empty<Observation>()
        };

        internal static bool BeforeAdmission(int call, Map map, ref AudioClip clip, ref SampleOneShot result, out Admission state)
        {
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            try { return AdmitContact(call,map,ref clip,ref result,out state); }
            finally { Measure("contact",call,began); }
        }
        static bool AdmitContact(int call, Map map, ref AudioClip clip, ref SampleOneShot result, out Admission state)
        {
            state=null;
            HashSet<SampleOneShot> native = NativePlaying();
            foreach (Voice stale in voices.Where(v=>!Owned(v)||!native.Contains(v.sample)||v.game!=Current.Game||v.map!=Find.CurrentMap
                ||(!v.source.isPlaying&&Find.TickManager?.Paused!=true)).ToArray()) Retire(stale,"stale_before_contact",false);
            if (!groups.TryGetValue(call,out Group group))
            {
                foreach(int stale in groups.Keys.Where(id=>!voices.Any(v=>v.call==id)&&SDService.Registry?.GetCall(id)==null).ToArray()) groups.Remove(stale);
                if(groups.Count>=GroupLimit) { result=null; return false; }
                groups[call]=group=new Group { call=call };
            }
            if(group.contacts>=MaxContacts) { Observe("contact_denied",call,reason:"contact_limit"); result=null; return false; }
            group.contacts++;
            // Retain the serialized compatibility marker, but it no longer
            // suppresses later genuine contacts. Loading never posts an event.
            CallRecord record=SDService.Registry?.GetCall(call);
            if(record!=null) record.eagleImpactAudioIssued=true;
            Voice voice=voices.LastOrDefault(v=>v.call==call&&Owned(v)&&native.Contains(v.sample));
            int offset=voice==null ? 0:voice.source.PlaybackFrame()+WriteLead();
            if(voice!=null&&offset+MaxLeafSamples>Rate*(CapacitySeconds-1))
            { Observe("contact_denied",call,voice,reason:"finite_resident_timeline_capacity");result=null;return false; }
            bool fresh=voice==null;
            if(fresh)
            {
                if(voices.Count>=MaxSources) { Observe("contact_denied",call,reason:"source_capacity"); result=null; return false; }
                voice=new Voice { call=call, game=Current.Game, map=map };
                voice.clip=OwnedMixClip.Mono("EagleImpactBranches_"+call+"_"+Time.frameCount,Rate*CapacitySeconds, Rate);
                voices.Add(voice); offset=0;
            }
            voice.grains.RemoveAll(g=>g.end<=offset);
            for(int b=0;b<branches.Length;b++)
            {
                Branch branch=branches[b];
                Grain[] active=voice.grains.Where(g=>g.branch==b&&g.end>offset&&g.killAt<0).ToArray();
                if(active.Length>=branch.limit)
                {
                    if(branch.killNewest)
                    { group.discarded++; Observe("discarded_newest",call,voice,b,active:active.Length,reason:"native_branch_limit"); continue; }
                    // Equal-priority approximation: the native bank selects the
                    // old voice. Actual Wwise distance/HDR priority is not known.
                    Grain victim=active.OrderBy(g=>g.offset).First();
                    victim.killAt=offset;victim.end=Math.Min(victim.end,offset+DeclickSamples);group.stolen++;
                    Observe("stolen_oldest",call,voice,b,victim,active.Length-1,reason:"equal_priority_native_oldest_policy");
                }
                int selected=Choose(branch), media=branch.media[selected];
                float[] input=Read(media);
                if(input==null) { Observe("stem_missing",call,voice,b,reason:media.ToString()); continue; }
                Grain grain=new Grain { branch=b,media=media,pcm=input,offset=offset,end=offset+input.Length,
                    gain=Mathf.Pow(10f,(branch.db[selected]+CommonGainDb)/20f) };
                voice.grains.Add(grain); group.admitted[b]++;
                int count=voice.grains.Count(g=>g.branch==b&&g.end>offset&&g.killAt<0);
                group.maxActive[b]=Math.Max(group.maxActive[b],count);
                Observe("stem_admitted",call,voice,b,grain,count);
            }
            voice.lastEnd=voice.grains.Select(g=>g.end).DefaultIfEmpty(offset).Max();
            Render(voice,offset); voice.contacts++;
            Observe("contact",call,voice);
            if(fresh) { clip=voice.clip; state=new Admission { voice=voice }; return true; }
            result=voice.sample; return false;
        }
        static int Choose(Branch branch)
        {
            random^=random<<13;random^=random>>17;random^=random<<5;
            int[] eligible=Enumerable.Range(0,branch.media.Length).Where(i=>!branch.history.Contains(i)).ToArray();
            int index=eligible[(int)(random%(uint)eligible.Length)];
            branch.history.Enqueue(index); while(branch.history.Count>branch.avoid) branch.history.Dequeue();
            return index;
        }
        static int WriteLead() { AudioSettings.GetDSPBufferSize(out int size,out int count); return Mathf.Clamp(size*2,256,Rate/10); }
        static void Render(Voice voice,int start)
        {
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            // Render only the next half-second. Future tails remain immutable
            // source PCM and are rendered as the actual cursor approaches them.
            // Contacts update branch metadata without touching six-second tails.
            float[] write=voice.write;Array.Clear(write,0,write.Length);
            int end=start+write.Length;
            foreach(Grain grain in voice.grains)
            {
                int first=Math.Max(start,grain.offset),last=Math.Min(end,grain.end);
                float[] input=grain.pcm;float gain=grain.gain;
                int killAt=grain.killAt,fadeEnd=killAt<0 ? first:Math.Min(last,killAt+DeclickSamples);
                for(int sample=first;sample<fadeEnd;sample++)
                    write[sample-start]+=input[sample-grain.offset]*gain*(1f-(sample-killAt)/(float)DeclickSamples);
                if(killAt>=0)continue;
                int inputAt=first-grain.offset,outputAt=first-start,count=last-first;
                for(int n=0;n<count;n++)write[outputAt+n]+=input[inputAt+n]*gain;
            }
            float peak=voice.peak;
            for(int i=0;i<write.Length;i++)
            {
                float value=write[i],absolute=value<0?-value:value;
                if(absolute>peak)peak=absolute;
                if(absolute>.9f)write[i]=(value<0?-1f:1f)*(.9f+.099f*(float)Math.Tanh((absolute-.9f)/.099f));
            }
            voice.peak=peak;
            if(!voice.clip.SetData(write,start)) throw new InvalidOperationException("Cannot write Eagle branch mix.");
            voice.renderedUntil=Math.Max(voice.renderedUntil,end);
            Measure("render",voice.call,began,write.Length,voice.grains.Count);
        }
        public static void PrepareRecordings()
        {
            if(pcm.Count==33)return;
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            preloading=true;
            try
            {
                foreach(Branch branch in branches)foreach(int media in branch.media)
                    if(Read(media)==null)throw new InvalidOperationException("Cannot preload qualified Eagle branch "+media);
            }
            finally{preloading=false;}
            Measure("preload",-1,began,pcm.Values.Sum(x=>x.Length),pcm.Count);
        }
        static void Measure(string operation,int call,long began,int samples=0,int grains=0)
        {
            if(!NativeRun.Active||performance.Count>=4096)return;
            performance.Add(new Performance {operation=operation,call=call,tick=SDService.Tick,frame=Time.frameCount,samples=samples,grains=grains,
                milliseconds=(System.Diagnostics.Stopwatch.GetTimestamp()-began)*1000d/System.Diagnostics.Stopwatch.Frequency});
        }
        static float[] Read(int media)
        {
            if(pcm.TryGetValue(media,out float[] cached)) return cached;
            if(!preloading)contactReadMisses++;
            try
            {
                if(SDMod.Content==null) return null;
                using(BinaryReader reader=new BinaryReader(File.OpenRead(OwnedContent.PathFor("Sounds/SuperDestroyer/EagleLayers/"+media+".wav"))))
                {
                    if(new string(reader.ReadChars(4))!="RIFF") throw new InvalidDataException("RIFF");
                    reader.ReadUInt32(); if(new string(reader.ReadChars(4))!="WAVE") throw new InvalidDataException("WAVE");
                    int channels=0,rate=0,bits=0,format=0; byte[] data=null;
                    while(reader.BaseStream.Position+8<=reader.BaseStream.Length)
                    {
                        string chunk=new string(reader.ReadChars(4)); int length=reader.ReadInt32(); long next=reader.BaseStream.Position+length+(length&1);
                        if(length<0||next>reader.BaseStream.Length) throw new InvalidDataException("chunk bounds");
                        if(chunk=="fmt ") { format=reader.ReadUInt16(); channels=reader.ReadUInt16();rate=reader.ReadInt32();reader.ReadInt32();reader.ReadUInt16();bits=reader.ReadUInt16(); }
                        if(chunk=="data") data=reader.ReadBytes(length);
                        reader.BaseStream.Position=next;
                    }
                    if(format!=1||rate!=Rate||bits!=16||(channels!=1&&channels!=2)||data==null||data.Length==0||data.Length%(channels*2)!=0)
                        throw new InvalidDataException("finite48k PCM16 mono/stereo contract");
                    int frames=data.Length/(channels*2); if(frames>MaxLeafSamples) throw new InvalidDataException("source duration");
                    cached=new float[frames];
                    for(int i=0;i<frames;i++) { float sum=0;for(int c=0;c<channels;c++) sum+=BitConverter.ToInt16(data,(i*channels+c)*2)/32768f; cached[i]=sum/channels; }
                    pcm[media]=cached; return cached;
                }
            }
            catch(Exception ex) { Log.ErrorOnce("[SuperDestroyer] Cannot read Eagle recorded leaf "+media+": "+ex.Message,media); return null; }
        }
        static HashSet<SampleOneShot> NativePlaying() => Find.SoundRoot?.oneShotManager?.PlayingOneShots==null
            ? new HashSet<SampleOneShot>():new HashSet<SampleOneShot>(Find.SoundRoot.oneShotManager.PlayingOneShots);
        static bool Owned(Voice voice) => !voice.retired&&voice.sample!=null&&voice.source!=null&&voice.sample.source==voice.source&&voice.source.clip==voice.clip;
        internal static void AfterAdmission(Admission state,SampleOneShot sample)
        {
            if(sample?.source!=null) foreach(Voice previous in voices.Where(v=>v.source==sample.source&&v.sample!=sample).ToArray()) Retire(previous,"source_reassigned",false);
            Voice voice=state?.voice; if(voice==null) return;
            voice.sample=sample;voice.source=sample?.source;
            if(!Owned(voice)) { Retire(voice,"native_admission_denied",false);return; }
            Observe("native_admitted",voice.call,voice);
        }
        internal static void ObserveFrame(HashSet<SampleOneShot> admitted)
        {
            foreach(Voice voice in voices.ToArray())
            {
                if(voice.game!=Current.Game||voice.map!=Find.CurrentMap) { Retire(voice,"map_or_game_exit",true);continue; }
                if(!Owned(voice)||!admitted.Contains(voice.sample)) { Retire(voice,"ownership_lost",false);continue; }
                int cursor=voice.source.PlaybackFrame();
                if(voice.source.isPlaying&&cursor>=voice.lastEnd) { voice.lastCursor=cursor;Observe("tail_complete",voice.call,voice);Retire(voice,"full_tail_consumed",true);continue; }
                if(!voice.source.isPlaying&&Find.TickManager?.Paused!=true) { Retire(voice,"native_stop",false);continue; }
                if(cursor+Rate/4<voice.lastCursor) { Retire(voice,"unexpected_cursor_reset",true);continue; }
                voice.lastCursor=cursor;
                int ahead=cursor+WriteLead();
                if(cursor>voice.renderedUntil)Observe("render_underrun",voice.call,voice,reason:"native_cursor_ahead_of_rendered_pcm");
                if(ahead+RenderAheadSamples>voice.renderedUntil+RenderAheadSamples/4)
                    Render(voice,Math.Max(ahead,voice.renderedUntil));
                if(NativeRun.Active&&Time.frameCount%3==0&&voice.lastFrame!=Time.frameCount&&Time.realtimeSinceStartup>=voice.lastAt+.1f)
                {
                    voice.lastFrame=Time.frameCount;voice.lastAt=Time.realtimeSinceStartup;
                    voice.source.GetOutputData(output,0);voice.outputPeak=output.Max(x=>Mathf.Abs(x));Observe("native_output",voice.call,voice);
                }
            }
        }
        static void Retire(Voice voice,string reason,bool stop)
        {
            if(voice.retired) return;
            bool owned=Owned(voice);Observe("retired",voice.call,voice,reason:reason);
            var manager=Find.SoundRoot?.oneShotManager;
            var native=manager==null ? null:NativeSamples.GetValue(manager) as List<SampleOneShot>;
            bool registered=voice.sample!=null&&native!=null&&native.Remove(voice.sample);
            if(stop&&owned) voice.source.Stop();
            // Never free a pooled source after it has another owner.
            if(registered&&owned) voice.sample.SampleCleanup();
            voice.retired=true; voices.Remove(voice);
            OwnedMixClip.Retire(voice.clip, voice.source, voice.sample);
            voice.grains.Clear();voice.write=null;
        }
        static void Observe(string stage,int call,Voice voice=null,int branch=-1,Grain grain=null,int active=0,string reason=null)
        {
            if(!NativeRun.Active||evidence.Count>=EvidenceLimit) return;
            evidence.Add(new Observation { stage=stage,call=call,branch=branch<0?0:branches[branch].id,
                media=grain?.media??0,offset=grain?.offset??0,end=grain?.end??0,stemSamples=grain?.pcm?.Length??0,
                active=active,limit=branch<0?0:branches[branch].limit,contacts=groups.TryGetValue(call,out Group group)?group.contacts:0,
                source=voice?.source==null?-1:voice.source.GetInstanceID(),cursor=voice?.source==null?voice?.lastCursor??0:voice.source.PlaybackFrame(),
                lastEnd=voice?.lastEnd??0,playing=voice?.source!=null&&voice.source.isPlaying,outputPeak=voice?.outputPeak??0,
                tick=SDService.Tick,frame=Time.frameCount,realtime=Time.realtimeSinceStartup,reason=reason });
        }
        public static void Reset()
        {
            foreach(Voice voice in voices.ToArray()) Retire(voice,"reset",true);
            groups.Clear();evidence.Clear();performance.Clear();contactReadMisses=0;foreach(Branch branch in branches) branch.history.Clear();random=0x8d317ba5;
        }
    }
    [HarmonyPatch(typeof(Effects),nameof(Effects.OnCallStart))]
    static class EagleImpactAudio_Prepare
    {
        static void Prefix(CallRecord call)
        {
            // Runs before the original gun request. No disk decode/conversion
            // is allowed to charge the finite firing/impact interval.
            if(call.kind==StratagemKind.Strafe)EagleImpactAudio.PrepareRecordings();
        }
    }
}
