import { createRoot } from 'react-dom/client';
import { useState } from 'react';
import '../src/styles/theme.css';
import { I18nProvider } from '../src/i18n';
import { SettingsPage, type SettingsSection } from '../src/pages/SettingsPage';
import type { AppLanguage, AppSettings, RecorderStatusSnapshot } from '../src/types/models';

const q = new URLSearchParams(location.search);
const language = (q.get('lang') ?? 'en') as AppLanguage;
const noop = () => {};
const resolved = async () => {};
function Fixture() {
  const [settings, setSettings] = useState({
    language, fps: 60, resolution: 'P1080', videoBitrateKbps: 8000, startWithWindows: true,
    hotkeys: { saveReplay: 'F8', toggleRecording: 'Ctrl+F4' }, audio: { captureSystemAudio: true,
      captureMicrophone: true, systemVolume: 1, microphoneVolume: 1, systemDeviceId: '', microphoneDeviceId: '',
      trackMode: 'DualTrack' }, maxStorageGb: 50, trashRetentionDays: 7, outputDirectory: 'C:\\Owl.Rec\\Videos',
    replayBufferSeconds: 60, replayPostSeconds: 5, uiZoomPercent: 125,
  } as AppSettings);
  const status = { ffmpegReady: true, ffmpegPath: 'C:\\Owl.Rec\\tools\\ffmpeg\\ffmpeg.exe',
    availableEncoders: ['h264_nvenc','h264_qsv','libx264','hevc_nvenc','hevc_qsv','libx265'] } as RecorderStatusSnapshot;
  return <I18nProvider language={language}><div className="dpm-ambient-bg h-screen">
    <SettingsPage section={(q.get('section') ?? 'general') as SettingsSection}
      tftPluginStatus="missing" tftUpdates={{ status:null, invoke:noop }} onRefreshTftPluginStatus={noop}
      onOpenDisclaimer={noop} appVersion="1.0.0" settings={settings} status={status}
      monitors={[{ index:0, name:'XV272U F3 (2560×1440) (Very long display identification)', width:2560, height:1440, isPrimary:true }]}
      playbackDevices={[]} recordingDevices={[]} usedStorageBytes={12e9}
      ffmpegDownloading={null} updateInfo={null} checkingUpdates={false} updateDownloading={null}
      pendingUpdateVersion={null} changelog={[]} loadingChangelog={false}
      onSaveSettings={async change => {
        const next = typeof change === 'function' ? change(settings) : change;
        document.documentElement.dataset.saves = String(Number(document.documentElement.dataset.saves ?? 0) + 1);
        document.documentElement.dataset.last = JSON.stringify(next);
        setSettings(next);
      }} onResetSettingsSection={resolved} onNotify={noop} onReprobeEncoders={resolved} onCheckFfmpeg={resolved}
      onCheckUpdates={resolved} onInstallUpdate={resolved} onApplyPendingRestart={resolved} onRefreshChangelog={resolved}/>
    </div></I18nProvider>;
}
createRoot(document.getElementById('root')!).render(<Fixture />);
