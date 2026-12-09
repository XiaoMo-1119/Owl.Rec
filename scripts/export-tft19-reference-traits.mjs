// Fixed trusted source imports only. No caller-controlled module or URL.
import { writeFile } from 'node:fs/promises';
import { set19EffectDetails } from '../src/frontend/src/components/tftSet19EffectDetails.ts';
import { getTftTraitReference } from '../src/frontend/src/components/tftOfficialTraitReference.ts';

if (process.argv.length !== 3) throw new Error('Usage: node --experimental-strip-types scripts/export-tft19-reference-traits.mjs NEW_TRAITS_JSON');
const source = 'riot-tft-set19-19.1-dec8';
const hotfix = {
  en: {label:'Patch history', text:'Arrow: 19.1 launch → Dec 8 balance update.'},
  'zh-TW': {label:'版本記錄', text:'箭頭：19.1 首版 → 12/8 平衡調整。'},
  'zh-CN': {label:'版本记录', text:'箭头：19.1 首版 → 12/8 平衡调整。'},
};
const ids = Object.keys(set19EffectDetails).sort();
if (ids.length !== 50) throw new Error('Curated source changed since this baseline; review before exporting.');
const traits = ids.map(id => ({
  id, locales: Object.fromEntries(Object.keys(hotfix).map(locale => {
    const trait = getTftTraitReference(id, locale, 19);
    if (!trait?.effects || !trait.description) throw new Error('Missing curated reference: ' + id + '/' + locale);
    const {dec8, ...effects} = trait.effects;
    // The wire schema has plain structured notes, no special web flags.
    if (dec8) effects.notes = [...effects.notes, hotfix[locale]];
    return [locale, {description:trait.description, breakpoints:trait.breakpoints ?? [], effects}];
  })),
}));
await writeFile(process.argv[2], JSON.stringify({schema:1, source, traits}) + '\n', {flag:'wx'});
console.log('Exported 50 curated localized trait tables; this does not establish compatibility with a particular client patch.');
