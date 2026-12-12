/// <reference types="vite/client" />

import { useLayoutEffect, useRef, type RefObject } from 'react';
import { bridge } from '../api/bridge';
import workletSource from './playbackAudio.worklet.js?raw';

type PlaybackLevel = { volume: number; muted: boolean };
type CapturableMedia = HTMLMediaElement & { captureStream?: () => MediaStream };

function connectAudioTrack(context: AudioContext, media: CapturableMedia, gain: GainNode) {
  const stream = media.captureStream!();
  let track: MediaStreamTrack | undefined;
  let source: MediaStreamAudioSourceNode | undefined;
  const update = () => {
    // The normal player displays the video. Only its audio is forwarded to Windows.
    for (const videoTrack of stream.getVideoTracks()) videoTrack.stop();
    const next = stream.getAudioTracks()[0];
    if (track === next) return;
    source?.disconnect();
    track = next;
    source = track ? context.createMediaStreamSource(new MediaStream([track])) : undefined;
    source?.connect(gain);
  };
  stream.addEventListener('addtrack', update);
  stream.addEventListener('removetrack', update);
  update();
  return {
    hasAudio: () => track?.readyState === 'live' && !track.muted,
    disconnect: () => {
      stream.removeEventListener('addtrack', update);
      stream.removeEventListener('removetrack', update);
      source?.disconnect();
      for (const captured of stream.getTracks()) captured.stop();
    },
  };
}

export function useDesktopPlaybackAudio(
  videoRef: RefObject<HTMLVideoElement | null>,
  src: string | undefined,
  { volume, muted }: PlaybackLevel,
  microphoneRef?: RefObject<HTMLAudioElement | null>,
  microphoneSrc?: string,
) {
  const level = useRef({ volume, muted });
  const applyLevel = useRef<() => void>(() => {});

  useLayoutEffect(() => {
    level.current = { volume, muted };
    applyLevel.current();
  }, [volume, muted]);

  useLayoutEffect(() => {
    const video = videoRef.current;
    if (!video) return;
    const microphone = microphoneRef?.current;
    const media: CapturableMedia[] = microphone ? [video, microphone] : [video];
    const webview = window.chrome?.webview;
    let context: AudioContext | undefined;
    let gain: GainNode | undefined;
    let worklet: AudioWorkletNode | undefined;
    let initializing = false;
    let unavailable = false;
    let disposed = false;
    let session: string | undefined;
    let ready = false;
    let nativeOutput = false;
    let generation = 0;
    const captures: ReturnType<typeof connectAudioTrack>[] = [];

    const send = (method: string, params: { session: string; pcm?: string }) =>
      webview?.postMessage({ method, params });
    const apply = () => {
      const { volume: currentVolume, muted: userMuted } = level.current;
      for (const element of media) {
        element.volume = currentVolume;
        element.muted = userMuted || nativeOutput;
      }
      if (gain) gain.gain.value = currentVolume;
      if ((userMuted || currentVolume === 0) && ready && session) send('playerAudio:flush', { session });
    };
    applyLevel.current = apply;
    apply();

    if (!webview || !src || !window.AudioWorkletNode || media.some(element => !element.captureStream)) {
      return () => { applyLevel.current = () => {}; };
    }

    const stop = () => {
      worklet?.port.postMessage({ generation: ++generation, enabled: false });
      if (worklet) void context?.suspend().catch(() => {});
      if (session) send('playerAudio:close', { session });
      session = undefined;
      ready = false;
      nativeOutput = false;
      apply();
    };
    const releaseAudio = () => {
      for (const capture of captures.splice(0)) capture.disconnect();
      worklet?.port.close();
      worklet = undefined;
      gain = undefined;
      if (context) void context.close().catch(() => {});
      context = undefined;
    };
    const fail = () => {
      if (disposed) return;
      unavailable = true;
      stop();
      releaseAudio();
    };
    const offFailure = bridge.on<string>('playerAudio:failed', failed => {
      if (session === failed) fail();
    });

    const canPlay = () => !disposed && !video.paused && !video.seeking &&
      !video.ended && video.readyState >= HTMLMediaElement.HAVE_FUTURE_DATA;
    const start = async () => {
      if (!canPlay() || unavailable || session || initializing) return;
      initializing = true;
      try {
        if (!worklet) {
          const audio = new AudioContext({ sampleRate: 48000, latencyHint: 'interactive' });
          context = audio;
          const moduleUrl = URL.createObjectURL(new Blob([workletSource], { type: 'text/javascript' }));
          const loadWorklet = audio.audioWorklet.addModule(moduleUrl).finally(() => URL.revokeObjectURL(moduleUrl));
          await Promise.all([loadWorklet, audio.resume()]);
          if (disposed) return;
          worklet = new AudioWorkletNode(audio, 'owlrec-playback-audio', {
            channelCount: 2, channelCountMode: 'explicit', outputChannelCount: [2],
          });
          worklet.addEventListener('processorerror', fail);
          gain = audio.createGain();
          gain.connect(worklet).connect(audio.destination);
          for (const element of media) captures.push(connectAudioTrack(audio, element, gain));
          worklet.port.onmessage = ({ data }: MessageEvent<{ generation: number; pcm: ArrayBuffer }>) => {
            if (!ready || !session || data.generation !== generation || video.paused || video.seeking) return;
            if (!nativeOutput) {
              if (!captures.some(capture => capture.hasAudio())) return;
              nativeOutput = true;
              apply();
            }
            if (level.current.muted || level.current.volume === 0) return;
            const pcm = btoa(String.fromCharCode(...new Uint8Array(data.pcm)));
            send('playerAudio:write', { session, pcm });
          };
          apply();
        } else {
          await context?.resume();
        }
      } catch {
        fail();
      } finally {
        initializing = false;
      }
      if (!canPlay() || unavailable || !worklet) return;
      const requested = crypto.randomUUID();
      session = requested;
      try {
        const opened = await bridge.invoke<boolean>('playerAudio:open', { session: requested });
        if (disposed || session !== requested) return;
        if (!opened) {
          fail();
          return;
        }
        ready = true;
        worklet.port.postMessage({ generation: ++generation, enabled: true });
      } catch {
        if (session === requested) fail();
      }
    };

    const startEvents = ['playing', 'canplay', 'seeked'];
    const stopEvents = ['pause', 'ended', 'waiting', 'seeking', 'emptied', 'error'];
    for (const event of startEvents) video.addEventListener(event, start);
    for (const event of stopEvents) video.addEventListener(event, stop);
    void start();
    return () => {
      disposed = true;
      for (const event of startEvents) video.removeEventListener(event, start);
      for (const event of stopEvents) video.removeEventListener(event, stop);
      offFailure();
      stop();
      releaseAudio();
      applyLevel.current = () => {};
    };
  }, [videoRef, src, microphoneRef, microphoneSrc]);
}
