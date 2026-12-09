// No recordings or game assets: a generated board with a known physical clock.
// Run from src/frontend with FFmpeg on PATH (or set OWLREC_FFMPEG).
import { spawnSync } from 'node:child_process';
import { mkdirSync } from 'node:fs';
import { dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const output = fileURLToPath(new URL('./media/tft-review-fixture.webm', import.meta.url));
mkdirSync(dirname(output), { recursive: true });
const ffmpeg = process.env.OWLREC_FFMPEG || 'ffmpeg';
const font = process.env.OWLREC_FIXTURE_FONT ?? (process.platform === 'win32' ? 'C:/Windows/Fonts/segoeui.ttf' : '');
const fontFilter = font ? 'fontfile=\'' + font.replaceAll('\\', '/').replaceAll(':', '\\:') + '\':' : '';
const box = (x, y, w, h, color, when) => `drawbox=x=${x}:y=${y}:w=${w}:h=${h}:color=0x${color}:t=fill${when ? `:enable='${when}'` : ''}`;
const caption = (x, y, size, color, text, when) =>
  `drawtext=${fontFilter}x=${x}:y=${y}:fontsize=${size}:fontcolor=0x${color}:text='${text}'${when ? `:enable='${when}'` : ''}`;
const filters = [
  box(34, 44, 572, 231, '1B3250'), box(39, 49, 562, 221, '253E62'),
  box(46, 57, 548, 204, '10243A'),
  box(62, 65, 516, 93, '1C3651'), box(62, 158, 516, 94, '173742'),
  box(62, 157, 516, 2, '487586'), box(36, 286, 568, 54, '192A42'),
  caption(36, 15, 16, 'B7CFFF', 'OWL.REC  /  SYNTHETIC REVIEW'),
  caption(444, 16, 14, 'B7CFFF', 'STAGE  2-1', 'lt(t,5)'),
  caption(441, 16, 14, 'B7CFFF', 'STAGE  3-2', 'between(t,7,17)'),
  caption(449, 16, 14, 'FFC697', 'EXCLUDED', 'between(t,5,6.999)'),
  caption(454, 16, 14, 'FFC697', 'FILE TAIL', 'gt(t,17)'),
  caption(36, 300, 13, 'C0D4FA', 'SHOP'),
];

for (let r = 0; r < 4; r++) for (let c = 0; c < 7; c++) {
  const x = 79 + c * 66 + (r % 2 ? 22 : 0);
  const y = 70 + r * 45;
  filters.push(box(x, y, 56, 39, r < 2 ? '335274' : '2C5362'), box(x+1,y+1,54,37,r < 2 ? '273F5C' : '244554'));
}
for (const [x,y,who,c] of [[152,112,'BARD','78C0F0'],[286,158,'AHRI','F893AE'],[426,202,'GALIO','74D3B0']]) {
  filters.push(box(x,y,26,25,'101B2B'), box(x+3,y+3,20,18,c), box(x-2,y+25,30,3,'79E7BC'), caption(x-1,y+31,10,'E3F0FF',who));
}
for(let i=0;i<5;i++) {
  const x=101+i*86;
  const colors=['567BAC','95538D','5C8D7E','AA794E','58699A'];
  filters.push(box(x,294,78,38,'354B6C'),box(x+2,296,74,34,colors[i]),
    box(x+2,296,74,34,colors[(i+2)%colors.length],'gte(t,9.5)'),
    caption(x+6,310,10,'E3F0FF',['AHRI','BARD','GALIO','EZREAL','POPPY'][i]));
}
filters.push(
  box(23,60,10,212,'52729C'), box(610,65,8,202,'52729C'),
  box(36,346,564,4,'263B5A'),
  box(36,346,125,4,'91ACF2','lt(t,5)'),
  box(36,346,247,4,'FFC697','between(t,5,6.999)'),
  box(36,346,440,4,'91ACF2','gte(t,7)'),
  caption(272,148,10,'F8D671','2 STAR','gte(t,12.75)'),
  caption(145,101,10,'F8D671','3 STAR','gte(t,15.5)'),
  caption(248,247,13,'FFC697','CUT OUT OF REPLAY','between(t,5,6.999)'),
);

const result = spawnSync(ffmpeg, ['-hide_banner', '-loglevel', 'error', '-y', '-f', 'lavfi',
  '-i', 'color=c=0x111A2B:s=640x360:r=24:d=18', '-vf', filters.join(','),
  '-c:v', 'libvpx', '-deadline', 'realtime', '-cpu-used', '6', '-g', '24', '-pix_fmt', 'yuv420p', output], { stdio: 'inherit' });
if (result.error) throw result.error;
if (result.status !== 0) process.exit(result.status ?? 1);
console.log('Generated an 18-second synthetic TFT board with a labeled file gap.');
