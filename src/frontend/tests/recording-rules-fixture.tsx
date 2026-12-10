import { useState } from 'react';
import { createRoot } from 'react-dom/client';
import '../src/styles/theme.css';
import { I18nProvider } from '../src/i18n';
import { GamesPage } from '../src/pages/GamesPage';
import type { AppLanguage, AppSettings, GameProfile, RecorderStatusSnapshot } from '../src/types/models';

const language = (new URLSearchParams(location.search).get('language') || 'zh-TW') as AppLanguage;
const profiles = ['generic', 'darktide', 'tft', 'lol', 'riot_valorant', 'riot_lor', 'cs2', 'overwatch2', 'apex_legends', 'pubg', 'r6_siege'].map(gameId => ({
  gameId, displayName: gameId, processNames: [], isBuiltIn: true, recordingMode: gameId === 'riot_valorant' ? 'ReplayBufferAndHighlights' : 'ManualOnly',
  eventFilter: {},
}) as GameProfile);

function Fixture() {
  const [settings, setSettings] = useState({ gameProfiles: profiles, autoDetectFullscreenGames: true } as AppSettings);
  return <I18nProvider language={language}>
    <main className="h-screen flex">
      <GamesPage settings={settings} status={{ webhookPort: 8799 } as RecorderStatusSnapshot}
        darktideDiagnostics={[]} darktideLogsDir="" tftFeaturesAvailable={false}
        onSaveSettings={async next => setSettings(next)} />
    </main>
  </I18nProvider>;
}

createRoot(document.getElementById('root')!).render(<Fixture />);
