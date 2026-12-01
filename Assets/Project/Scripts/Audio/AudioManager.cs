using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class AudioManager : MonoBehaviour
{
    public enum Cue
    {
        HoverIn, HoverOut, ButtonClick, TransitionIn, TransitionOut,
        RoleRoll, RoleConfirm, InfoRoleBurst, InfoBannerClash, RoundStart,
        RoundResultCue, RoundResultBuildup, RoundResultBurst, RoundResultCut,
        TimeTick, TimeOut, LowStaminaCue, EmptyStaminaCue, EmptyStamina,
        EndScreenBuildup, EndScreenBurst,
        SimpleWhoosh1, SimpleWhoosh2,
        Footstep, Jump, Landing, HighLanding, Slide, VaultClimb, PoleSpin, SprayTag,
        TokenSpawn, BuffTokenPickup, NerfTokenPickup, TokenDestroyed
    }

    [Serializable]
    private sealed class Sound
    {
        public AudioClip clip;
        [Min(0f), Tooltip("Seconds after the associated event before playback begins.")]
        public float offset;
    }

    [Header("Default volume")]
    [SerializeField, Range(0f, 1f)] private float masterVolume = 1f;
    [SerializeField, Range(0f, 1f)] private float sfxVolume = 1f;
    [SerializeField, Range(0f, 1f)] private float bgmVolume = 1f;

    [Header("General Audio")]
    [SerializeField] private Sound SimpleWhoosh1;
    [SerializeField] private Sound SimpleWhoosh2;

    [Header("Main Menu")]
    [SerializeField] private Sound hoverIn;
    [SerializeField] private Sound hoverOut;
    [SerializeField] private Sound buttonClick;
    [SerializeField] private Sound transitionIn;
    [SerializeField] private Sound transitionOut;

    [Header("Gameplay UI")]
    [SerializeField] private Sound roleRoll;
    [SerializeField] private Sound roleConfirm;
    [SerializeField] private Sound infoRoleBurst;
    [SerializeField] private Sound infoBannerClash;
    [SerializeField] private Sound roundStart;
    [SerializeField] private Sound roundResultCue;
    [SerializeField] private Sound roundResultBuildup;
    [SerializeField] private Sound roundResultBurst;
    [SerializeField] private Sound roundResultCut;
    [SerializeField] private Sound timeTick;
    [SerializeField] private Sound timeOut;
    [SerializeField] private Sound lowStaminaCue;
    [SerializeField] private Sound emptyStaminaCue;
    [SerializeField] private Sound emptyStamina;

    [Header("Endscreen")]
    [SerializeField] private Sound endScreenBuildup;
    [SerializeField] private Sound endScreenBurst;

    [Header("Gameplay SFX")]
    [SerializeField] private Sound footstep;
    [SerializeField] private Sound jump;
    [SerializeField] private Sound landing;
    [SerializeField] private Sound highLanding;
    [SerializeField] private Sound slide;
    [SerializeField] private Sound vaultClimb;
    [SerializeField] private Sound poleSpin;
    [SerializeField] private Sound sprayTag;

    [Header("Tokens")]
    [SerializeField] private Sound tokenSpawn;
    [SerializeField] private Sound buffTokenPickup;
    [SerializeField] private Sound nerfTokenPickup;
    [SerializeField] private Sound tokenDestroyed;

    [Header("Background Music")]
    [SerializeField] private AudioClip mainMenuBgm;
    [SerializeField] private AudioClip endScreenBgm;
    [SerializeField] private AudioClip gameplayBgm;
    [SerializeField] private AudioClip gameplayEndingBgm;
    [SerializeField, Min(0f)] private float menuMusicGap = 1.5f;
    [SerializeField, Min(0f)] private float taggedMusicFade = 0.35f;
    [SerializeField, Range(10f, 22000f)] private float pauseMusicCutoff = 600f;

    private const string MasterKey = "Audio.MasterVolume";
    private const string SfxKey = "Audio.SfxVolume";
    private const string BgmKey = "Audio.BgmVolume";
    private static AudioManager instance;
    private readonly List<PendingSound> pending = new();
    private readonly List<Voice> voices = new();
    private AudioSource music;
    private bool volumeSettingsDirty;
    private AudioSource endingMusic;
    private AudioSource pauseMusic;
    private MusicMode musicMode;
    private Behaviour musicOwner;
    private Scene musicScene;
    private bool musicPaused;
    private double pauseCopyAt = double.PositiveInfinity;
    private int pauseRequestSample;
    private double repeatMusicAt = double.PositiveInfinity;
    private float musicFadeDuration, musicFadeRemaining;
    private float musicGain = 1f;
    private int musicFadeStartFrame;

    private enum MusicMode { None, Manual, Repeat, SceneExit, Round, Tagged, TimedOut }

    public static AudioManager Instance => instance;

    public float MasterVolume
    {
        get => masterVolume;
        set => SetVolume(ref masterVolume, MasterKey, value);
    }

    public float SfxVolume
    {
        get => sfxVolume;
        set => SetVolume(ref sfxVolume, SfxKey, value);
    }

    public float BgmVolume
    {
        get => bgmVolume;
        set => SetVolume(ref bgmVolume, BgmKey, value);
    }

    private struct PendingSound
    {
        public Cue Cue;
        public AudioClip Clip;
        public Behaviour Owner;
        public float Remaining;
        public int RequestedFrame;
        public bool FollowGameplayPause;
        public bool WorldSpace;
        public Vector3? FixedPosition;
        public float Pitch;
    }

    private sealed class Voice
    {
        public AudioSource Source;
        public Cue Cue;
        public Behaviour Owner;
        public Scene Scene;
        public bool FollowGameplayPause;
        public bool WorldSpace;
        public bool FollowOwner;
        public bool Paused;
        public bool Active;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetInstance() => instance = null;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Bootstrap()
    {
        if (instance != null) return;
        var prefab = Resources.Load<GameObject>("AudioManager");
        if (prefab != null) Instantiate(prefab);
        else Debug.LogError("The AudioManager prefab is missing from Resources.");
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }
        instance = this;
        DontDestroyOnLoad(gameObject);
        masterVolume = ReadVolume(MasterKey, masterVolume);
        sfxVolume = ReadVolume(SfxKey, sfxVolume);
        bgmVolume = ReadVolume(BgmKey, bgmVolume);
        music = gameObject.AddComponent<AudioSource>();
        endingMusic = gameObject.AddComponent<AudioSource>();
        music.playOnAwake = false;
        music.spatialBlend = 0f;
        endingMusic.playOnAwake = false;
        endingMusic.spatialBlend = 0f;
        var pauseEmitter = new GameObject("Paused Gameplay Music");
        pauseEmitter.transform.SetParent(transform, false);
        pauseMusic = pauseEmitter.AddComponent<AudioSource>();
        pauseMusic.playOnAwake = false;
        pauseMusic.spatialBlend = 0f;
        pauseEmitter.AddComponent<AudioLowPassFilter>().cutoffFrequency = pauseMusicCutoff;
        UpdateMusicVolume();
        SceneManager.sceneUnloaded += OnSceneUnloaded;
    }

    private void OnDestroy()
    {
        if (instance != this) return;
        SceneManager.sceneUnloaded -= OnSceneUnloaded;
        instance = null;
    }

    public static void Play(Cue cue, Behaviour owner) => instance?.Request(cue, owner, false);
    public static void PlayGameplay(Cue cue, Behaviour owner) => instance?.Request(cue, owner, true);
    public static void PlayWorld(Cue cue, Behaviour owner, Vector3? position = null, float pitch = 1f) =>
        instance?.Request(cue, owner, true, worldSpace: true, fixedPosition: position, pitch: pitch);

    public static void CancelWorld(Behaviour owner)
    {
        if (instance == null) return;
        instance.pending.RemoveAll(sound => sound.WorldSpace && sound.Owner == owner);
        foreach (var voice in instance.voices)
        {
            if (voice.Active && voice.WorldSpace && voice.Owner == owner)
                Release(voice);
        }
    }

    public static void Cancel(Cue cue, Behaviour owner, bool stopPlaying = false)
    {
        if (instance == null) return;
        instance.RemovePending(cue, owner);
        if (!stopPlaying) return;
        foreach (var voice in instance.voices)
        {
            if (voice.Active && voice.Cue == cue && voice.Owner == owner)
                Release(voice);
        }
    }

    public void PlayMusic(AudioClip clip, bool loop = true)
    {
        if (clip == null)
        {
            StopMusic();
            return;
        }
        if (musicMode == MusicMode.Manual && music.clip == clip && music.isPlaying)
        {
            music.loop = loop;
            return;
        }

        StopMusic();
        musicMode = MusicMode.Manual;
        PlayTrack(music, clip, loop);
    }

    public void StopMusic()
    {
        music.Stop();
        music.clip = null;
        endingMusic.Stop();
        endingMusic.clip = null;
        StopPauseCopy();
        musicMode = MusicMode.None;
        musicOwner = null;
        musicScene = default;
        musicPaused = false;
        repeatMusicAt = double.PositiveInfinity;
        musicFadeDuration = musicFadeRemaining = 0f;
        musicGain = 1f;
        UpdateMusicVolume();
    }

    public static void PlayMainMenuMusic(Behaviour owner) =>
        instance?.StartScopedMusic(owner, instance.mainMenuBgm, MusicMode.Repeat);

    public static void PlayEndscreenMusic(Behaviour owner) =>
        instance?.StartScopedMusic(owner, instance.endScreenBgm, MusicMode.Repeat);

    public static void StartRoundMusic(RoundController round) =>
        instance?.StartScopedMusic(round, instance.gameplayBgm, MusicMode.Round);

    public static void EndRoundMusic(RoundController round, RoundWinner winner) =>
        instance?.FinishRoundMusic(round, winner);

    public static void BeginPauseMusic(RoundController round)
    {
        if (instance != null && round != null && instance.musicOwner == round)
            instance.BeginPauseCopy();
    }

    public static void EndPauseMusic(RoundController round)
    {
        if (instance != null && round != null && instance.musicOwner == round)
        {
            instance.StopPauseCopy();
            if (!GameplayPauseController.IsPaused)
                instance.SetMusicPaused(false);
        }
    }

    public static void AbandonRoundMusic(RoundController round)
    {
        if (instance != null && round != null && instance.musicOwner == round)
            instance.StopMusic();
    }

    private void BeginPauseCopy()
    {
        bool copyCurrentTrack = musicMode == MusicMode.Round && music.isPlaying &&
            music.clip != null && music.clip.samples > 0;
        pauseRequestSample = copyCurrentTrack ? music.timeSamples : 0;
        SetMusicPaused(true);
        if (!copyCurrentTrack) return;

        // Pause reaches the audio thread asynchronously. Let the mixer consume
        // the pause command before using the held sample as the copy's anchor.
        AudioSettings.GetDSPBufferSize(out int frames, out _);
        pauseCopyAt = AudioSettings.dspTime + 2.0 * frames / Mathf.Max(1, AudioSettings.outputSampleRate);
    }

    private void StartPauseCopyWhenReady()
    {
        if (AudioSettings.dspTime < pauseCopyAt) return;
        pauseCopyAt = double.PositiveInfinity;
        if (musicMode != MusicMode.Round || music.clip == null) return;

        pauseMusic.clip = music.clip;
        pauseMusic.loop = true;
        int heldSample = Mathf.Max(pauseRequestSample, music.timeSamples);
        pauseMusic.timeSamples = Mathf.Clamp(heldSample, 0, pauseMusic.clip.samples - 1);
        pauseMusic.Play();
    }

    private void StopPauseCopy()
    {
        pauseCopyAt = double.PositiveInfinity;
        pauseMusic.Stop();
        pauseMusic.clip = null;
    }

    public static void FadeSceneMusic(Behaviour owner, float seconds)
    {
        if (instance == null || instance.musicOwner != owner || instance.musicMode != MusicMode.Repeat)
            return;

        instance.musicMode = MusicMode.SceneExit;
        instance.FadePrimaryTrack(seconds);
    }

    private void StartScopedMusic(Behaviour owner, AudioClip track, MusicMode mode)
    {
        if (owner == null || !owner.isActiveAndEnabled) return;
        StopMusic();
        if (track == null && mode == MusicMode.Repeat) return;

        musicMode = mode;
        musicOwner = owner;
        musicScene = owner.gameObject.scene;
        PlayTrack(music, track);
        SetMusicPaused(mode == MusicMode.Round && GameplayPauseController.IsPaused);
    }

    private void FinishRoundMusic(RoundController round, RoundWinner winner)
    {
        if (musicOwner != round || musicMode != MusicMode.Round) return;
        if (winner == RoundWinner.Evader)
        {
            // The full round track already includes its own composed ending.
            musicMode = MusicMode.TimedOut;
            return;
        }
        if (winner != RoundWinner.Chaser) return;

        musicMode = MusicMode.Tagged;
        PlayTrack(endingMusic, gameplayEndingBgm);
        if (musicPaused) endingMusic.Pause();
        FadePrimaryTrack(taggedMusicFade);
    }

    private static void PlayTrack(AudioSource source, AudioClip track, bool loop = false)
    {
        if (track == null) return;
        source.clip = track;
        source.loop = loop;
        source.Play();
    }

    private void FadePrimaryTrack(float seconds)
    {
        musicFadeDuration = musicFadeRemaining = Mathf.Max(0f, seconds);
        musicFadeStartFrame = Time.frameCount;
        if (musicFadeRemaining == 0f)
            music.Stop();
    }

    private void SetMusicPaused(bool paused)
    {
        if (musicPaused == paused) return;
        musicPaused = paused;
        if (paused)
        {
            music.Pause();
            endingMusic.Pause();
        }
        else
        {
            music.UnPause();
            endingMusic.UnPause();
        }
    }

    private void UpdateScopedMusic(bool gameplayPaused)
    {
        if (musicMode == MusicMode.None || musicMode == MusicMode.Manual) return;
        if (musicOwner == null || !musicOwner.isActiveAndEnabled)
        {
            StopMusic();
            return;
        }

        bool roundMusic = musicMode == MusicMode.Round || musicMode == MusicMode.Tagged || musicMode == MusicMode.TimedOut;
        SetMusicPaused(roundMusic && gameplayPaused);
        if (musicPaused)
        {
            StartPauseCopyWhenReady();
            return;
        }

        if (musicFadeRemaining > 0f && Time.frameCount != musicFadeStartFrame)
        {
            float elapsed = musicMode == MusicMode.Tagged ? Time.deltaTime : Time.unscaledDeltaTime;
            musicFadeRemaining = Mathf.Max(0f, musicFadeRemaining - elapsed);
            musicGain = musicFadeRemaining / musicFadeDuration;
            UpdateMusicVolume();
            if (musicFadeRemaining == 0f) music.Stop();
        }

        if (musicMode == MusicMode.Repeat)
        {
            if (music.isPlaying || music.clip.loadState == AudioDataLoadState.Loading)
            {
                repeatMusicAt = double.PositiveInfinity;
                return;
            }

            double now = AudioSettings.dspTime;
            if (double.IsPositiveInfinity(repeatMusicAt))
                repeatMusicAt = now + menuMusicGap;
            if (now >= repeatMusicAt)
            {
                music.timeSamples = 0;
                music.Play();
                repeatMusicAt = double.PositiveInfinity;
            }
        }
        else if ((musicMode == MusicMode.SceneExit || musicMode == MusicMode.Tagged || musicMode == MusicMode.TimedOut) &&
                 !music.isPlaying && !endingMusic.isPlaying)
        {
            StopMusic();
        }
    }

    private void UpdateMusicVolume()
    {
        float volume = masterVolume * bgmVolume;
        music.volume = volume * musicGain;
        endingMusic.volume = volume;
        pauseMusic.volume = volume;
    }

    private void Request(Cue cue, Behaviour owner, bool followGameplayPause, bool worldSpace = false,
        Vector3? fixedPosition = null, float pitch = 1f)
    {
        if (owner == null || !owner.isActiveAndEnabled) return;
        Sound sound = GetSound(cue);
        if (sound?.clip == null) return;
        var request = new PendingSound
        {
            Cue = cue,
            Clip = sound.clip,
            Owner = owner,
            Remaining = Mathf.Max(0f, sound.offset),
            RequestedFrame = Time.frameCount,
            FollowGameplayPause = followGameplayPause,
            WorldSpace = worldSpace,
            FixedPosition = fixedPosition,
            Pitch = pitch
        };
        if (request.Remaining <= 0f && (!followGameplayPause || !GameplayPauseController.IsPaused))
            StartVoice(request);
        else
            pending.Add(request);
    }

    private void LateUpdate()
    {
        bool paused = GameplayPauseController.IsPaused;
        UpdateScopedMusic(paused);
        foreach (var voice in voices)
        {
            if (!voice.Active) continue;
            if (voice.WorldSpace && (voice.Owner == null || !voice.Owner.isActiveAndEnabled))
            {
                Release(voice);
                continue;
            }
            if (voice.FollowOwner)
                voice.Source.transform.position = voice.Owner.transform.position;
            bool pauseVoice = paused && voice.FollowGameplayPause;
            if (pauseVoice != voice.Paused)
            {
                if (pauseVoice)
                {
                    if (!voice.Source.isPlaying)
                    {
                        Release(voice);
                        continue;
                    }
                    voice.Source.Pause();
                }
                else
                    voice.Source.UnPause();
                voice.Paused = pauseVoice;
            }
            if (!voice.Paused && !voice.Source.isPlaying)
                Release(voice);
        }

        for (int i = 0; i < pending.Count;)
        {
            var request = pending[i];
            if (request.Owner == null || !request.Owner.isActiveAndEnabled)
            {
                pending.RemoveAt(i);
                continue;
            }
            if (request.RequestedFrame == Time.frameCount || (request.FollowGameplayPause && paused))
            {
                i++;
                continue;
            }
            request.Remaining -= Time.unscaledDeltaTime;
            if (request.Remaining <= 0f)
            {
                StartVoice(request);
                pending.RemoveAt(i);
                continue;
            }
            pending[i++] = request;
        }
    }

    private void StartVoice(PendingSound request)
    {
        var voice = voices.Find(item => !item.Active);
        if (voice == null)
        {
            var emitter = new GameObject("SFX Voice");
            emitter.transform.SetParent(transform, false);
            var source = emitter.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.dopplerLevel = 0f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = 5f;
            source.maxDistance = 35f;
            voice = new Voice { Source = source };
            voices.Add(voice);
        }
        voice.Active = true;
        voice.Cue = request.Cue;
        voice.Owner = request.Owner;
        voice.Scene = request.Owner.gameObject.scene;
        voice.FollowGameplayPause = request.FollowGameplayPause;
        voice.WorldSpace = request.WorldSpace;
        voice.FollowOwner = request.WorldSpace && !request.FixedPosition.HasValue;
        voice.Source.transform.position = request.FixedPosition ??
            (request.WorldSpace ? request.Owner.transform.position : transform.position);
        voice.Source.spatialBlend = request.WorldSpace ? 1f : 0f;
        voice.Source.pitch = request.Pitch;
        voice.Source.volume = masterVolume * sfxVolume;
        voice.Source.clip = request.Clip;
        voice.Source.Play();
    }

    private void RemovePending(Cue cue, Behaviour owner)
    {
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            if (pending[i].Cue == cue && pending[i].Owner == owner)
                pending.RemoveAt(i);
        }
    }

    private void OnSceneUnloaded(Scene scene)
    {
        if (musicScene == scene) StopMusic();
        pending.RemoveAll(request => request.Owner == null || request.Owner.gameObject.scene == scene);
        foreach (var voice in voices)
        {
            if (voice.Active && voice.Scene == scene && voice.Cue != Cue.TransitionOut)
                Release(voice);
        }
    }

    private static void Release(Voice voice)
    {
        voice.Source.Stop();
        voice.Source.clip = null;
        voice.Owner = null;
        voice.Paused = false;
        voice.Active = false;
    }

    private static float ReadVolume(string key, float defaultValue) =>
        Mathf.Clamp01(PlayerPrefs.GetFloat(key, defaultValue));

    private void SetVolume(ref float backingField, string key, float volume)
    {
        if (float.IsNaN(volume)) return;
        volume = Mathf.Clamp01(volume);
        if (backingField == volume) return;
        backingField = volume;
        PlayerPrefs.SetFloat(key, volume);
        volumeSettingsDirty = true;
        UpdateMusicVolume();
        foreach (var voice in voices)
            voice.Source.volume = masterVolume * sfxVolume;
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused && instance == this) SaveVolumeSettings();
    }

    public void SaveVolumeSettings()
    {
        if (!volumeSettingsDirty) return;
        PlayerPrefs.Save();
        volumeSettingsDirty = false;
    }

    private Sound GetSound(Cue cue) => cue switch
    {
        Cue.HoverIn => hoverIn,
        Cue.HoverOut => hoverOut,
        Cue.ButtonClick => buttonClick,
        Cue.TransitionIn => transitionIn,
        Cue.TransitionOut => transitionOut,
        Cue.RoleRoll => roleRoll,
        Cue.RoleConfirm => roleConfirm,
        Cue.InfoRoleBurst => infoRoleBurst,
        Cue.InfoBannerClash => infoBannerClash,
        Cue.RoundStart => roundStart,
        Cue.RoundResultCue => roundResultCue,
        Cue.RoundResultBuildup => roundResultBuildup,
        Cue.RoundResultBurst => roundResultBurst,
        Cue.RoundResultCut => roundResultCut,
        Cue.TimeTick => timeTick,
        Cue.TimeOut => timeOut,
        Cue.LowStaminaCue => lowStaminaCue,
        Cue.EmptyStaminaCue => emptyStaminaCue,
        Cue.EmptyStamina => emptyStamina,
        Cue.EndScreenBuildup => endScreenBuildup,
        Cue.EndScreenBurst => endScreenBurst,
        Cue.SimpleWhoosh1 => SimpleWhoosh1,
        Cue.SimpleWhoosh2 => SimpleWhoosh2,
        Cue.Footstep => footstep,
        Cue.Jump => jump,
        Cue.Landing => landing,
        Cue.HighLanding => highLanding,
        Cue.Slide => slide,
        Cue.VaultClimb => vaultClimb,
        Cue.PoleSpin => poleSpin,
        Cue.SprayTag => sprayTag,
        Cue.TokenSpawn => tokenSpawn,
        Cue.BuffTokenPickup => buffTokenPickup,
        Cue.NerfTokenPickup => nerfTokenPickup,
        Cue.TokenDestroyed => tokenDestroyed,
        _ => null
    };
}
