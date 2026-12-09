import { createRoot } from 'react-dom/client';
import { ClipPortrait } from '../src/components/ClipPortrait';
import { I18nProvider } from '../src/i18n';
import type { ClipRecord } from '../src/types/models';
import '../src/styles/theme.css';

const roles = ['veteran', 'zealot', 'psyker', 'ogryn', 'adamant', 'broker', 'cryptic', 'dauntless',
  'Skitarii Alpha Primus', '護教軍', undefined, 'unknown-role'];

createRoot(document.getElementById('root')!).render(
  <I18nProvider language="zh-TW">
    <div className="flex gap-3 p-4">{roles.map((role, index) =>
      <div key={index} data-clip={index}>
        <ClipPortrait clip={{ gameId: 'darktide', gameName: 'Darktide', metadata: { characterName: role } } as ClipRecord}
          className="w-12 h-12" gameIconSize={30} />
      </div>
    )}</div>
  </I18nProvider>,
);
