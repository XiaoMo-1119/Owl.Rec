import { StrictMode, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { VideoPlayer } from '../src/components/VideoPlayer';
import { I18nProvider } from '../src/i18n';
import '../src/styles/theme.css';

function Fixture() {
  const videoRef = useRef<HTMLVideoElement>(null);
  const [duration, setDuration] = useState(90);
  const [time, setTime] = useState(0);
  const mode = new URLSearchParams(location.search).get('layout');
  return <main className="flex h-screen flex-col gap-4 overflow-hidden p-6">
    <div id="other-fullscreen">Unrelated fullscreen content</div>
    <div className="flex min-h-0 w-full max-w-2xl">
      <VideoPlayer reviewLayout={mode === 'standard' ? undefined : mode === 'expanded' ? 'expanded' : 'compact'}
        src="/synthetic-fullscreen-video.webm"
        videoRef={videoRef} duration={duration} currentTime={time}
        onLoadedMetadata={setDuration} onTimeUpdate={setTime} trackPlaybackBounds={false}
        onTogglePlayback={() => {
          const video = videoRef.current;
          if (!video) return;
          if (video.paused) void video.play();
          else video.pause();
        }}
        onSeek={position => {
          const video = videoRef.current;
          if (video) video.currentTime = Math.max(0, Math.min(position, duration));
        }}
      />
    </div>
  </main>;
}

createRoot(document.getElementById('root')!).render(
  <StrictMode><I18nProvider language="en"><Fixture /></I18nProvider></StrictMode>,
);
