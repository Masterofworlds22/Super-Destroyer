using System;
using System.Reflection;
using RimWorld;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // One soundtrack across all open tables. The scheduler uses absolute seconds,
    // so pausing its voice alone would still expire songs and scheduled silence.
    internal static class SDLoadoutAudio
    {
        static readonly FieldInfo Native = Field("audioSource");
        static readonly FieldInfo End = Field("songEndTime");
        static readonly FieldInfo Next = Field("nextSongStartTime");
        static readonly FieldInfo Fade = Field("fadeInStarted");
        static FieldInfo Field(string name) => typeof(MusicManagerPlay).GetField(name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        internal static AudioSource Source { get; private set; }
        internal static AudioSource PickerSource { get; private set; }
        internal static AudioSource SelectionSource { get; private set; }
        internal static int SelectionCount { get; private set; }
        // One voice per loadout square lets a quick series of picks finish naturally.
        static readonly AudioSource[] choices = new AudioSource[4];
        static AudioClip offensive, supply, defensive;
        static int nextChoice;
        static MusicManagerPlay owner;
        static AudioSource background;
        static AudioClip backgroundClip;
        static SongDef song;
        static float started, end, next, fade;
        static bool paused, failed;

        static bool Eligible(Dialog_SDContract dialog)
            => dialog.Session != null && !dialog.Session.Closed && !ContractTableSessions.Loading
                && ReferenceEquals(dialog.Session.GameAtOpen, Current.Game)
                && dialog.ContractTable?.Map == Find.CurrentMap;

        static bool HasLoadout()
        {
            if (ContractTableSessions.Loading) return false;
            var windows = Find.WindowStack.Windows;
            for (int i = windows.Count - 1; i >= 0; i--)
                if (windows[i] is Dialog_SDContract dialog && Eligible(dialog)) return true;
            return false;
        }

        internal static void Update()
        {
            if (!UnityData.IsInMainThread) return;
            try
            {
                var manager = (Current.Root as Root_Play)?.musicManagerPlay;
                if (manager == null || !HasLoadout())
                {
                    failed = false;
                    Release();
                    return;
                }
                if (failed) return;
                if (owner != null && owner != manager) Release();
                if (owner == null)
                {
                    // Leave an already-disabled manager under its existing owner's control.
                    if (manager.disabled) return;
                    if (Native == null || End == null || Next == null || Fade == null)
                        throw new MissingFieldException("Unsupported RimWorld music scheduler.");
                    var native = (AudioSource)Native.GetValue(manager);
                    if (native == null) return;
                    Begin(manager, native);
                }
                else if (!manager.disabled || background == null || Source == null || PickerSource == null ||
                    manager.CurrentSong != song || background.clip != backgroundClip || background.isPlaying)
                {
                    // A different system replaced the song. Never replay a stale clip over it.
                    failed = true;
                    Release();
                    return;
                }
                Source.volume = .72f * Prefs.VolumeMusic;
                float ui = .65f * Prefs.VolumeUI;
                PickerSource.volume = ui;
                foreach (var voice in choices) voice.volume = ui;
            }
            catch (Exception e) { Fail(e); }
        }

        static bool CanPlay(Dialog_SDContract dialog) => PickerSource != null && Eligible(dialog)
            && Find.WindowStack.Windows.Contains(dialog);

        internal static void PickerOpened(Dialog_SDContract dialog)
        {
            if (!CanPlay(dialog)) return;
            try
            {
                PickerSource.volume = .65f * Prefs.VolumeUI;
                PickerSource.Play();
            }
            catch (Exception e) { Fail(e); }
        }

        internal static void Selected(Dialog_SDContract dialog, StratagemKind kind)
        {
            if (!CanPlay(dialog)) return;
            try
            {
                // Scrolling can show multiple groups. Use the accepted item, never the tab.
                var category = Dialog_SDContract.CategoryFor(kind);
                SelectionSource = choices[nextChoice];
                nextChoice = (nextChoice + 1) % choices.Length;
                SelectionSource.clip = category == SDLoadoutCategory.Supply ? supply
                    : category == SDLoadoutCategory.Defensive ? defensive : offensive;
                SelectionSource.volume = .65f * Prefs.VolumeUI;
                SelectionSource.Play();
                SelectionCount++;
            }
            catch (Exception e) { Fail(e); }
        }

        static AudioClip Clip(string role)
        {
            // Reuse this mod's imported assets. The long Ogg can stream directly
            // without a second, fully decoded copy in the resident effects cache.
            var clip = SDMod.Content.GetContentHolder<AudioClip>().Get("SuperDestroyer/" + role);
            if (clip == null || clip.channels != 2 || clip.samples <= 0)
                throw new InvalidOperationException("Missing or invalid stereo loadout clip: " + role);
            return clip;
        }

        static AudioSource MakeSource(Transform parent, string role, AudioClip clip, bool loop, float volume)
        {
            var root = new GameObject("SD_" + role);
            try
            {
                root.transform.parent = parent;
                var source = root.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.bypassEffects = source.bypassListenerEffects = source.bypassReverbZones = true;
                source.priority = 0;
                source.spatialBlend = 0;
                source.loop = loop;
                source.volume = volume;
                source.clip = clip;
                return source;
            }
            catch { UnityEngine.Object.Destroy(root); throw; }
        }

        static void Begin(MusicManagerPlay manager, AudioSource native)
        {
            // Resolve every asset before making any change to the normal player.
            var theme = Clip("MissionPreparation");
            var open = Clip("LoadoutOpen");
            offensive = Clip("LoadoutOffensive");
            supply = Clip("LoadoutSupply");
            defensive = Clip("LoadoutDefensive");
            var parent = native.transform.parent;
            Source = MakeSource(parent, "LoadoutTheme", theme, true, .72f * Prefs.VolumeMusic);
            PickerSource = MakeSource(parent, "LoadoutOpen", open, false, .65f * Prefs.VolumeUI);
            for (int i = 0; i < choices.Length; i++)
                choices[i] = MakeSource(parent, "LoadoutChoice" + i, null, false, .65f * Prefs.VolumeUI);
            end = (float)End.GetValue(manager);
            next = (float)Next.GetValue(manager);
            fade = (float)Fade.GetValue(manager);
            started = Time.time;
            background = native;
            backgroundClip = native.clip;
            song = manager.CurrentSong;
            owner = manager;
            owner.disabled = true;
            paused = native.isPlaying;
            if (paused) native.Pause();
            Source.Play();
            if (!Source.isPlaying) throw new InvalidOperationException("Loadout theme did not start.");
        }

        static void Shift(FieldInfo field, float before, float elapsed)
        {
            if (before > 0f && (float)field.GetValue(owner) == before) field.SetValue(owner, before + elapsed);
        }

        static void Stop(AudioSource source)
        {
            if (source == null) return;
            source.Stop();
            UnityEngine.Object.Destroy(source.gameObject);
        }

        static void Release()
        {
            if (owner == null && Source == null && PickerSource == null && offensive == null) return;
            try
            {
                Stop(Source);
                Stop(PickerSource);
                foreach (var voice in choices) Stop(voice);
            }
            finally
            {
                Source = PickerSource = SelectionSource = null;
                Array.Clear(choices, 0, choices.Length);
                nextChoice = 0;
                offensive = supply = defensive = null;
                try
                {
                    if (owner != null && owner.disabled && (Current.Root as Root_Play)?.musicManagerPlay == owner &&
                        background != null && ReferenceEquals(Native.GetValue(owner), background) &&
                        owner.CurrentSong == song && background.clip == backgroundClip && !background.isPlaying)
                    {
                        float elapsed = Mathf.Max(0f, Time.time - started);
                        Shift(End, end, elapsed);
                        Shift(Next, next, elapsed);
                        Shift(Fade, fade, elapsed);
                        if (paused)
                        {
                            background.volume = owner.CurSanitizedVolume;
                            background.UnPause();
                        }
                    }
                }
                finally
                {
                    if (owner != null) owner.disabled = false;
                    owner = null;
                    background = null;
                    backgroundClip = null;
                    song = null;
                    paused = false;
                }
            }
        }

        static void Fail(Exception error)
        {
            failed = true;
            try { Release(); }
            catch (Exception cleanup) { error = new AggregateException(error, cleanup); }
            Log.WarningOnce("[SuperDestroyer] Loadout audio unavailable. " + error, 438171);
        }
    }
}
