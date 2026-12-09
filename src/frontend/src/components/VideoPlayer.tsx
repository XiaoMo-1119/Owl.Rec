import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import {
  AlertTriangle,
  Maximize2,
  Minimize2,
  Pause,
  Play,
  RefreshCw,
  RotateCcw,
  RotateCw,
  Trash2,
  Volume2,
  VolumeX,
} from 'lucide-react';
import { formatDuration } from '../api/bridge';
import { EditableNumberValue } from '../components/EditableNumberValue';
import { useI18n } from '../i18n';

interface VideoPlayerProps {
  reviewLayout?: 'compact' | 'expanded';
  pinToPlaybackPane?: boolean;
  src: string;
  microphoneSrc?: string;
  videoRef: React.RefObject<HTMLVideoElement | null>;
  duration: number;
  currentTime: number;
  fileMissing?: boolean;
  filePath?: string;
  onLoadedMetadata: (durationSec: number) => void;
  onTimeUpdate: (timeSec: number) => void;
  onTogglePlayback: () => void;
  onSeek: (timeSec: number) => void;
  trackPlaybackBounds: boolean;
  onRetryLoad?: () => void;
  onMediaError?: () => void;
  onRemoveMissing?: () => void;
}

type PlaybackAudio = { volume: number; muted: boolean };
const AUDIO_KEY = 'owlrec.libraryPlaybackAudio.v1';
const defaultAudio: PlaybackAudio = { volume: 1, muted: false };

function readPlaybackAudio(): PlaybackAudio {
  try {
    const raw = window.localStorage.getItem(AUDIO_KEY);
    if (raw !== null) {
      const audio = JSON.parse(raw);
      if (typeof audio?.volume === 'number' && Number.isFinite(audio.volume) &&
          audio.volume >= 0 && audio.volume <= 1 && typeof audio.muted === 'boolean') {
        return { volume: audio.volume, muted: audio.muted };
      }
    }
  } catch { /* Corrupt or unavailable storage must not prevent playback. */ }
  return defaultAudio;
}

const SPEED_PRESETS = [0.5, 0.75, 1, 1.25, 1.5, 2, 2.5, 3, 4];

function ReviewSeekBar({ currentTime, duration, seekDisabled, onSeek }: {
  currentTime: number; duration: number; seekDisabled: boolean; onSeek: (time: number) => void;
}) {
  const { t } = useI18n();
  const [seekFocusedByPointer, setSeekFocusedByPointer] = useState(false);
  const clock = Math.min(duration, Math.max(0, currentTime));
  const toPercent = (seconds: number) => seconds / duration * 100;
  const seekPointer = (input: HTMLInputElement, x: number) => {
    const { left, width } = input.getBoundingClientRect();
    const fraction = Math.max(0, Math.min(1, (x - left) / Math.max(1, width)));
    onSeek(fraction * duration);
  };

  return (
    <div data-testid="tft-video-progress" className="relative -mt-4 h-10">
      <input type="range" min={0} max={duration} step="any" value={clock} disabled={seekDisabled}
        aria-label={t('clip.tftVideoProgress')}
        aria-valuetext={`${formatDuration(clock)} / ${formatDuration(duration)}`}
        onClick={event => event.stopPropagation()}
        onDoubleClick={event => event.stopPropagation()}
        onBlur={() => setSeekFocusedByPointer(false)}
        onKeyDown={event => {
          setSeekFocusedByPointer(false);
          const step = event.shiftKey ? 10 : 5;
          const direction = event.key === 'ArrowLeft' || event.key === 'ArrowDown' ? -1
            : event.key === 'ArrowRight' || event.key === 'ArrowUp' ? 1 : 0;
          if (direction === 0) return;
          event.preventDefault();
          event.stopPropagation();
          onSeek(Math.min(duration, Math.max(0, clock + direction * step)));
        }}
        onChange={event => onSeek(event.currentTarget.valueAsNumber)}
        onPointerDown={event => {
          if (!event.isPrimary || event.button !== 0) return;
          // A drag can continue outside the overlay without clicking the video.
          event.preventDefault();
          setSeekFocusedByPointer(true);
          event.currentTarget.focus({ preventScroll: true });
          event.currentTarget.setPointerCapture(event.pointerId);
          seekPointer(event.currentTarget, event.clientX);
        }}
        onPointerMove={event => {
          if (event.currentTarget.hasPointerCapture(event.pointerId))
            seekPointer(event.currentTarget, event.clientX);
        }}
        onPointerUp={event => {
          if (!event.currentTarget.hasPointerCapture(event.pointerId)) return;
          seekPointer(event.currentTarget, event.clientX);
          event.currentTarget.releasePointerCapture(event.pointerId);
        }}
        className="peer absolute inset-0 z-10 m-0 h-full w-full touch-none cursor-pointer opacity-0 active:cursor-ew-resize disabled:cursor-default"
        data-testid="tft-video-seek" />
      <div data-testid="tft-video-visible-track" aria-hidden="true"
        className={`pointer-events-none absolute inset-x-0 top-1/2 h-1 -translate-y-1/2 rounded-full bg-white/[0.16] transition-[height,background-color] peer-hover:h-1.5 peer-hover:bg-white/[0.22] peer-active:h-1.5 ${seekFocusedByPointer
          ? '' : 'peer-focus-visible:ring-1 peer-focus-visible:ring-offset-2 peer-focus-visible:ring-[#82DBF7] peer-focus-visible:ring-offset-[#0A0D16]'}`}>
        <span className="absolute inset-y-0 left-0 rounded-full bg-gradient-to-r from-[#818CF8] via-[#A6B0F2] to-[#82DBF7]" style={{ width: `${toPercent(clock)}%` }} />
      </div>
      <span aria-hidden="true"
        className={`pointer-events-none absolute top-1/2 size-2 -translate-x-1/2 -translate-y-1/2 rounded-full bg-white opacity-45 transition-[opacity,scale] peer-hover:scale-125 peer-hover:opacity-100 peer-active:scale-150 peer-active:opacity-100 ${seekFocusedByPointer
          ? '' : 'peer-focus-visible:scale-125 peer-focus-visible:opacity-100'}`}
        style={{ left: `${toPercent(clock)}%` }} />
    </div>
  );
}

export function VideoPlayer({
  src,
  reviewLayout,
  pinToPlaybackPane = false,
  microphoneSrc,
  videoRef,
  duration,
  currentTime,
  fileMissing = false,
  filePath,
  onLoadedMetadata,
  onTimeUpdate,
  onTogglePlayback,
  onSeek,
  trackPlaybackBounds,
  onRetryLoad,
  onMediaError,
  onRemoveMissing,
}: VideoPlayerProps) {
  const { t } = useI18n();
  const containerRef = useRef<HTMLDivElement>(null);
  const microphoneRef = useRef<HTMLAudioElement>(null);
  const progressRef = useRef<HTMLDivElement>(null);
  const hideTimerRef = useRef<number | null>(null);
  const autoVerifiedSrcRef = useRef<string | null>(null);
  const timeUpdateRef = useRef(onTimeUpdate);

  const [playing, setPlaying] = useState(false);
  const [{ muted, volume }, setPlaybackAudio] = useState(readPlaybackAudio);
  const [playbackRate, setPlaybackRate] = useState(1);
  const [isFullscreen, setIsFullscreen] = useState(false);
  const [controlsVisible, setControlsVisible] = useState(true);
  const [speedOpen, setSpeedOpen] = useState(false);
  const [mediaError, setMediaError] = useState(false);

  useEffect(() => {
    setMediaError(false);
    autoVerifiedSrcRef.current = null;
  }, [src, fileMissing]);

  // Apply before playback can start, including a separate microphone track when present.
  useLayoutEffect(() => {
    for (const media of [videoRef.current, microphoneRef.current]) {
      if (media) { media.volume = volume; media.muted = muted; }
    }
  }, [volume, muted, videoRef, src, microphoneSrc, fileMissing]);

  useEffect(() => { timeUpdateRef.current = onTimeUpdate; }, [onTimeUpdate]);

  useEffect(() => {
    const video = videoRef.current;
    const mic = microphoneRef.current;
    if (!video || !mic || !microphoneSrc) return;

    const sync = () => {
      mic.volume = video.volume;
      mic.muted = video.muted;
      mic.playbackRate = video.playbackRate;
      if (!mic.readyState) return;
      if (Math.abs(mic.currentTime - video.currentTime) > 0.12) mic.currentTime = video.currentTime;
      if (video.paused || video.seeking || video.ended || video.readyState < HTMLMediaElement.HAVE_FUTURE_DATA) mic.pause();
      else if (mic.paused && !mic.ended) void mic.play().catch(() => {});
    };
    const pause = () => mic.pause();
    const events = ['playing', 'pause', 'seeking', 'seeked', 'ratechange', 'volumechange', 'timeupdate', 'ended'];
    for (const event of events) video.addEventListener(event, sync);
    video.addEventListener('waiting', pause);
    mic.addEventListener('canplay', sync);
    sync();
    return () => {
      pause();
      for (const event of events) video.removeEventListener(event, sync);
      video.removeEventListener('waiting', pause);
      mic.removeEventListener('canplay', sync);
    };
  }, [microphoneSrc, videoRef]);

  useEffect(() => {
    if (!playing || !trackPlaybackBounds) return;
    let frameId: number;
    const tick = () => {
      const video = videoRef.current;
      if (video && !video.seeking && !video.paused) timeUpdateRef.current(video.currentTime);
      frameId = requestAnimationFrame(tick);
    };
    frameId = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(frameId);
  }, [playing, trackPlaybackBounds, videoRef]);

  const showMissingOverlay = fileMissing || mediaError;
  const compactControlSizing = reviewLayout !== undefined || pinToPlaybackPane;

  const safeDuration = Math.max(0.1, duration);
  const pct = Math.min(100, Math.max(0, (currentTime / safeDuration) * 100));

  useEffect(() => {
    const onFsChange = () => {
      setIsFullscreen(Boolean(document.fullscreenElement));
      setControlsVisible(true);
    };
    document.addEventListener('fullscreenchange', onFsChange);
    return () => document.removeEventListener('fullscreenchange', onFsChange);
  }, []);

  const bumpActivity = () => {
    setControlsVisible(true);
    if (hideTimerRef.current) window.clearTimeout(hideTimerRef.current);
    if (playing) {
      hideTimerRef.current = window.setTimeout(() => {
        setControlsVisible(false);
        setSpeedOpen(false);
      }, 2400);
    }
  };

  useEffect(() => {
    if (reviewLayout) return;
    bumpActivity();
    return () => {
      if (hideTimerRef.current) window.clearTimeout(hideTimerRef.current);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [playing, reviewLayout]);

  const skip = (deltaSec: number) => {
    onSeek(currentTime + deltaSec);
  };

  const rememberAudio = (next: PlaybackAudio) => {
    setPlaybackAudio(next);
    // Persist explicit user changes only; opening a clip must never replace a saved level.
    try { window.localStorage.setItem(AUDIO_KEY, JSON.stringify(next)); } catch { /* Still usable in this player. */ }
  };
  const toggleMute = () => rememberAudio({ volume, muted: !muted });
  const handleVolumeChange = (nextVol: number) => rememberAudio({ volume: nextVol, muted: nextVol === 0 });

  const handleRateChange = (rate: number) => {
    const vid = videoRef.current;
    if (vid) vid.playbackRate = rate;
    setPlaybackRate(rate);
    setSpeedOpen(false);
  };

  const toggleFullscreen = async () => {
    const container = containerRef.current;
    if (!container) return;
    if (!document.fullscreenElement) {
      await container.requestFullscreen();
    } else {
      await document.exitFullscreen();
    }
  };

  const seekFromClientX = (clientX: number) => {
    const bar = progressRef.current;
    if (!bar) return;
    const rect = bar.getBoundingClientRect();
    const ratio = Math.min(1, Math.max(0, (clientX - rect.left) / rect.width));
    onSeek(ratio * duration);
  };

  const startScrub = (e: React.MouseEvent) => {
    e.stopPropagation();
    seekFromClientX(e.clientX);
    const onMove = (ev: MouseEvent) => seekFromClientX(ev.clientX);
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  return (
    <div
      ref={containerRef}
      data-testid="clip-video-player"
      onMouseMove={reviewLayout ? undefined : bumpActivity}
      onMouseLeave={reviewLayout ? undefined : () => playing && setControlsVisible(false)}
      className={`group/player ${pinToPlaybackPane ? 'tft-anchored-player' : 'relative'} ${reviewLayout
        ? '@container/player aspect-video w-full min-h-0 shrink-0'
        : `flex-1 min-h-[320px] ${pinToPlaybackPane ? '@container/player' : ''}`} rounded-md bg-[#05070D] border border-white/[0.1] overflow-hidden flex items-center justify-center shadow-2xl select-none ${
        isFullscreen ? 'rounded-none border-none' : ''
      }`}
    >
      <video
        ref={videoRef}
        src={fileMissing ? undefined : src}
        onClick={onTogglePlayback}
        onDoubleClick={() => void toggleFullscreen()}
        onPlay={() => setPlaying(true)}
        onPause={() => setPlaying(false)}
        onEnded={(e) => {
          setPlaying(false);
          onTimeUpdate(e.currentTarget.currentTime);
        }}
        onError={() => {
          setPlaying(false);
          setMediaError(true);
          if (!fileMissing && autoVerifiedSrcRef.current !== src) {
            autoVerifiedSrcRef.current = src;
            onMediaError?.();
          }
        }}
        onLoadedData={() => setMediaError(false)}
        onLoadedMetadata={(e) => {
          setMediaError(false);
          const d = e.currentTarget.duration;
          if (Number.isFinite(d) && d > 0) onLoadedMetadata(d);
        }}
        onTimeUpdate={(e) => onTimeUpdate(e.currentTarget.currentTime)}
        className={`w-full h-full object-contain cursor-pointer ${isFullscreen ? 'max-h-screen' : compactControlSizing ? '' : 'max-h-[calc(100vh-240px)]'}`}
      />
      {!fileMissing && microphoneSrc && (
        <audio ref={microphoneRef} src={microphoneSrc} preload="metadata" />
      )}

      {showMissingOverlay && (
        <div
          onClick={(e) => e.stopPropagation()}
          className={`absolute inset-0 bg-[#06080F]/92 backdrop-blur-md flex flex-col items-center justify-center p-6 text-center z-20 ${compactControlSizing ? 'tft-player-media-message' : ''}`}
        >
          <div className="max-w-md w-full rounded-xl dpm-glass-modal neon-edge-bottom neon-edge-bottom--loss p-5 space-y-3">
            <div className="w-11 h-11 mx-auto rounded-full bg-[#F03A38]/15 border border-[#F03A38]/45 flex items-center justify-center text-[#F03A38]">
              <AlertTriangle className="w-5 h-5" />
            </div>
            <div className="space-y-1">
              <h3 className="text-sm font-bold text-white">
                {fileMissing ? t('clip.fileMissingTitle') : t('clip.playbackErrorTitle')}
              </h3>
              <p className="text-xs text-[#CDCECF] leading-relaxed">
                {fileMissing ? t('clip.fileMissingDesc') : t('clip.playbackErrorDesc')}
              </p>
            </div>
            {filePath && (
              <p className="px-2.5 py-1.5 rounded bg-[#0A0D16] border border-white/[0.08] font-mono-stats text-[10.5px] text-[#9B9C9E] break-all">
                {filePath}
              </p>
            )}
            <div className="flex flex-wrap items-center justify-center gap-2 pt-1">
              {onRetryLoad && (
                <button
                  type="button"
                  onClick={onRetryLoad}
                  className="btn-press inline-flex items-center gap-1.5 px-3 py-1.5 rounded-md bg-white/[0.08] hover:bg-white/[0.14] border border-white/[0.14] text-xs font-semibold text-white cursor-pointer"
                >
                  <RefreshCw className="w-3.5 h-3.5 text-[#82DBF7]" />
                  {t('clip.retryLoad')}
                </button>
              )}
              {fileMissing && onRemoveMissing && (
                <button
                  type="button"
                  onClick={onRemoveMissing}
                  className="btn-press inline-flex items-center gap-1.5 px-3 py-1.5 rounded-md bg-[#F03A38]/18 hover:bg-[#F03A38]/30 border border-[#F03A38]/45 text-xs font-semibold text-[#FCA5A5] hover:text-white cursor-pointer"
                >
                  <Trash2 className="w-3.5 h-3.5" />
                  {t('clip.removeMissing')}
                </button>
              )}
            </div>
          </div>
        </div>
      )}

      {/* Center Play Overlay when Paused (Crisp blue-violet button without blur smear) */}
      {!playing && !showMissingOverlay && (
        <button
          onClick={onTogglePlayback}
          className="btn-press absolute w-14 h-14 rounded-full bg-gradient-to-br from-[#6366F1] via-[#7C6BF6] to-[#8B5CF6] border border-white/40 hover:border-white/70 flex items-center justify-center text-white shadow-[0_10px_30px_rgba(99,102,241,0.55)] cursor-pointer"
          title={t('player.play')}
        >
          <Play className="w-6 h-6 fill-white stroke-white ml-0.5" strokeWidth={1.5} />
        </button>
      )}

      {/* Playback controls */}
      <div
        onClick={(e) => e.stopPropagation()}
        className={`absolute video-control-surface rounded-lg transition-opacity duration-200 ${reviewLayout && !isFullscreen
          ? 'inset-x-1.5 bottom-1.5 px-2 py-1.5' : `bottom-3 left-3 right-3 px-3.5 py-2.5 ${reviewLayout ? '' : 'space-y-2'}`} ${
          reviewLayout || controlsVisible || !playing ? 'opacity-100' : 'opacity-0 pointer-events-none'
        }`}
      >
        {reviewLayout && <ReviewSeekBar currentTime={currentTime} duration={safeDuration} seekDisabled={showMissingOverlay} onSeek={onSeek} />}
        {/* Standard player seek bar is unchanged. */}
        {!reviewLayout && <div
          ref={progressRef}
          onMouseDown={startScrub}
          className="relative h-2.5 flex items-center cursor-pointer group/seek"
        >
          <div className="w-full h-1.5 rounded-full bg-white/[0.15] group-hover/seek:bg-white/[0.22] overflow-hidden transition-colors">
            <div
              style={{ width: `${pct}%` }}
              className="h-full bg-gradient-to-r from-[#818CF8] via-[#A6B0F2] to-[#82DBF7] shadow-[0_0_10px_rgba(130,219,247,0.65)]"
            />
          </div>
          <div
            style={{ left: `${pct}%` }}
            className="absolute -ml-1.5 w-3 h-3 rounded-full bg-white shadow-[0_0_10px_rgba(166,176,242,0.9)] opacity-0 group-hover/seek:opacity-100 transition-opacity"
          />
        </div>}

        {/* Bottom Buttons Row */}
        <div className={`flex items-center justify-between gap-3 text-xs ${compactControlSizing ? '@max-[25rem]/player:gap-1.5' : ''}`}>
          <div className={`flex items-center gap-1.5 ${compactControlSizing ? 'min-w-0 @max-[25rem]/player:gap-0.5' : ''}`}>
            <button
              onClick={onTogglePlayback}
              className="btn-press w-7 h-7 rounded-md bg-white/[0.08] hover:bg-white/[0.15] text-white flex items-center justify-center cursor-pointer"
              title={playing ? t('player.pause') : t('player.play')}
            >
              {playing ? <Pause className="w-3.5 h-3.5 fill-current" /> : <Play className="w-3.5 h-3.5 fill-current ml-0.5" />}
            </button>

            <button
              onClick={() => skip(-5)}
              className="btn-press w-7 h-7 rounded-md hover:bg-white/[0.1] text-[#CDCECF] hover:text-white flex items-center justify-center cursor-pointer"
              title={t('player.back5s')}
            >
              <RotateCcw className="w-3.5 h-3.5" />
            </button>
            <button
              onClick={() => skip(5)}
              className="btn-press w-7 h-7 rounded-md hover:bg-white/[0.1] text-[#CDCECF] hover:text-white flex items-center justify-center cursor-pointer"
              title={t('player.fwd5s')}
            >
              <RotateCw className="w-3.5 h-3.5" />
            </button>

            {/* Volume */}
            <div className="flex items-center gap-1.5 ml-1 group/vol">
              <button
                onClick={toggleMute}
                className="btn-press w-7 h-7 rounded-md hover:bg-white/[0.1] text-[#CDCECF] hover:text-white flex items-center justify-center cursor-pointer"
                title={muted ? t('player.unmute') : t('player.mute')}
              >
                {muted || volume === 0 ? <VolumeX className="w-3.5 h-3.5 text-[#F03A38]" /> : <Volume2 className="w-3.5 h-3.5 text-[#82DBF7]" />}
              </button>
              <input
                type="range"
                min={0}
                max={1}
                step={0.05}
                value={muted ? 0 : volume}
                onChange={(e) => handleVolumeChange(Number(e.target.value))}
                className={`w-16 accent-[#A6B0F2] cursor-pointer ${compactControlSizing ? '@max-[28rem]/player:w-10 @max-[23rem]/player:hidden' : ''}`}
              />
              <EditableNumberValue
                value={Math.round((muted ? 0 : volume) * 100)}
                min={0}
                max={100}
                suffix="%"
                className={`text-[11px] text-[#82DBF7] w-10 text-right ${compactControlSizing ? '@max-[29rem]/player:hidden' : ''}`}
                inputClassName="w-10"
                onCommit={(pct) => handleVolumeChange(pct / 100)}
              />
            </div>

            <span className={`ml-2 font-mono-stats text-[11px] text-[#E8E8E8] ${compactControlSizing ? 'whitespace-nowrap @max-[25rem]/player:ml-0.5 @max-[16rem]/player:hidden' : ''}`}>
              {formatDuration(currentTime)} <span className="text-[#686B6E]">/</span>{' '}
              <span className="text-[#9B9C9E]">{formatDuration(safeDuration)}</span>
            </span>
          </div>

          <div className="flex items-center gap-1.5">
            {/* Speed Dropdown */}
            <div className="relative">
              <button
                onClick={() => setSpeedOpen((s) => !s)}
                className="btn-press px-2 py-1 rounded-md bg-white/[0.07] hover:bg-white/[0.14] border border-white/[0.1] font-mono-stats text-[11px] font-semibold text-[#DECCFB] cursor-pointer"
              >
                {playbackRate}x
              </button>
              {speedOpen && (
                <div className="tab-fade video-control-surface absolute bottom-full right-0 mb-2 py-1 rounded-md min-w-[76px] max-h-56 overflow-y-auto z-30">
                  {SPEED_PRESETS.map((r) => (
                    <button
                      key={r}
                      onClick={() => handleRateChange(r)}
                      className={`w-full px-3 py-1 text-left font-mono-stats text-[11px] cursor-pointer ${
                        playbackRate === r ? 'bg-[#A6B0F2]/20 text-white font-bold' : 'text-[#CDCECF] hover:bg-white/[0.08]'
                      }`}
                    >
                      {r}x
                    </button>
                  ))}
                </div>
              )}
            </div>

            {/* Real Fullscreen Toggle */}
            <button
              onClick={() => void toggleFullscreen()}
              className="btn-press w-7 h-7 rounded-md bg-white/[0.08] hover:bg-white/[0.16] text-white flex items-center justify-center cursor-pointer"
              title={isFullscreen ? t('player.exitFullscreen') : t('player.fullscreen')}
            >
              {isFullscreen ? <Minimize2 className="w-3.5 h-3.5 text-[#FFD47D]" /> : <Maximize2 className="w-3.5 h-3.5" />}
            </button>
          </div>
        </div>
      </div>
    </div>
  );
}
