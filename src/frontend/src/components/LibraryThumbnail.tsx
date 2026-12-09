import { useEffect, useRef, useState } from 'react';
import { FileQuestion, ImageOff, Loader2, Play } from 'lucide-react';
import { bridge, formatDuration } from '../api/bridge';
import { useI18n } from '../i18n';
import type { ClipRecord } from '../types/models';

type PosterState = 'loading' | 'generating' | 'ready' | 'failed' | 'missing';
type Repair = 'ready' | 'failed' | 'missing';
const inFlight = new Map<string, Promise<Repair>>();
function repair(id: string, unreadable: boolean): Promise<Repair> {
  const active = inFlight.get(id);
  if (active) return active;
  const task = bridge.invoke<Repair>('clips:ensureThumbnail', { clipId: id, unreadable })
    .catch(() => 'failed' as const).finally(() => inFlight.delete(id));
  inFlight.set(id, task);
  return task;
}

function MutedPreview({ src, duration, onUnavailable }: {
  src: string; duration: number; onUnavailable: () => void;
}) {
  const video = useRef<HTMLVideoElement>(null);
  const [playing, setPlaying] = useState(false);
  useEffect(() => {
    const el = video.current;
    if (!el) return;
    el.defaultMuted = true;
    el.muted = true;
    el.src = src;
    let alive = true;
    void el.play().catch(() => { if (alive) onUnavailable(); });
    return () => {
      alive = false;
      el.pause();
      el.removeAttribute('src');
      el.load(); // Also release the server range request and the decoder immediately on leave.
    };
  }, [src]); // onUnavailable is local to this hover, not a playback preference.
  return <video ref={video} muted playsInline loop preload="none" aria-hidden="true" disablePictureInPicture
    className={'absolute inset-0 size-full object-cover pointer-events-none ' + (playing ? '' : 'invisible')}
    onLoadedMetadata={e => {
      if (Number.isFinite(duration) && duration > 4 && Number.isFinite(e.currentTarget.duration))
        e.currentTarget.currentTime = Math.min(3, duration * .1, e.currentTarget.duration * .1);
    }}
    onPlaying={() => setPlaying(true)} onError={onUnavailable} />;
}

// Mounted per clip + original poster identity. No <video>, video preload, audio setting changes or
// playback until a real pointer dwells on the thumbnail, not merely anywhere on the row.
export function LibraryThumbnail({ clip, base, disabled }: {
  clip: ClipRecord; base: string; disabled: boolean;
}) {
  const { t } = useI18n();
  const frame = useRef<HTMLDivElement>(null);
  const [visible, setVisible] = useState(false);
  const [over, setOver] = useState(false);
  const [preview, setPreview] = useState(false);
  const [previewError, setPreviewError] = useState(false);
  const [lost, setLost] = useState(false);
  const [brokenImage, setBrokenImage] = useState(false);
  const [revision, setRevision] = useState('');
  const [state, setState] = useState<PosterState>('loading');
  const missing = clip.fileMissing || lost || state === 'missing';
  const poster = (clip.thumbnailPath || revision) && base ? base + '/thumb/' + encodeURIComponent(clip.id) + revision : '';
  const canPreview = visible && over && !disabled && !missing && !previewError && !!base;

  useEffect(() => {
    const el = frame.current;
    if (!el) return;
    const observer = new IntersectionObserver(([entry]) => setVisible(entry.isIntersecting));
    observer.observe(el);
    const hidden = () => { if (document.hidden) { setPreview(false); setOver(false); } };
    const blur = () => { setPreview(false); setOver(false); };
    document.addEventListener('visibilitychange', hidden);
    window.addEventListener('blur', blur);
    return () => { observer.disconnect(); document.removeEventListener('visibilitychange', hidden); window.removeEventListener('blur', blur); };
  }, []);

  useEffect(() => {
    if (missing || !visible || (!brokenImage && clip.thumbnailPath) || revision || !base) return;
    let active = true;
    setState('generating');
    void repair(clip.id, brokenImage).then(result => {
      if (!active) return;
      if (result === 'ready') {
        setRevision('?repaired=' + Date.now());
        setState('loading');
      } else setState(result === 'missing' ? 'missing' : 'failed');
    });
    return () => { active = false; };
  }, [clip.id, clip.thumbnailPath, base, visible, brokenImage, revision, missing]);

  useEffect(() => {
    if (!canPreview) { setPreview(false); return; }
    const timer = window.setTimeout(() => setPreview(true), 220);
    return () => clearTimeout(timer);
  }, [canPreview]);

  function previewUnavailable() {
    setPreviewError(true);
    // A decoding error does NOT mean the source is missing. Only a fresh host file check can say that.
    void bridge.invoke<ClipRecord | null>('clips:get', { clipId: clip.id }).then(result => {
      if (result?.fileMissing === true) setLost(true);
    }).catch(() => {});
  }

  const display = missing ? 'missing' : state;
  const msg = display === 'missing' ? 'library.thumb.missing' : display === 'failed' ? 'library.thumb.failed' :
    display === 'generating' ? 'library.thumb.generating' : 'library.thumb.loading';
  const Icon = display === 'missing' ? FileQuestion : display === 'failed' ? ImageOff : Loader2;
  return <div ref={frame} data-poster-state={display}
    onPointerEnter={e => { if (e.pointerType !== 'touch') { setPreviewError(false); setOver(true); } }}
    onPointerLeave={() => { setOver(false); setPreview(false); }}
    onPointerCancel={() => { setOver(false); setPreview(false); }}
    className="match-thumb relative w-[112px] h-[62px] shrink-0 rounded bg-[#10131C] overflow-hidden border border-white/[0.08]">
    {poster && !missing && display !== 'failed' && <img src={poster} alt="" loading="lazy"
      className={'size-full object-cover ' + (display === 'ready' ? '' : 'invisible')}
      onLoad={() => setState('ready')}
      onError={() => { if (revision) setState('failed'); else setBrokenImage(true); }} />}
    {display !== 'ready' && <span className="absolute inset-0 flex flex-col items-center justify-center gap-0.5 px-0.5 text-center text-[9px] leading-[11px] font-medium text-[#BBC5D8]">
      <Icon aria-hidden="true" size={13} className={display === 'generating' || display === 'loading' ? 'motion-safe:animate-spin' : ''} />
      {t(msg)}
    </span>}
    {preview && canPreview && <MutedPreview src={base + '/media/' + encodeURIComponent(clip.id)}
      duration={clip.durationSeconds} onUnavailable={previewUnavailable} />}
    {display === 'ready' && <span className="absolute bottom-1 right-1 inline-flex items-center gap-0.5 px-1 rounded bg-[#060708]/85 text-[10px] font-mono-stats text-white">
      <Play size={8} aria-hidden="true" />{formatDuration(clip.durationSeconds)}
    </span>}
  </div>;
}
