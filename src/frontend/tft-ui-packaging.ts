import { createHash } from 'node:crypto';
import { lstat, mkdir, readFile, readdir, realpath, writeFile } from 'node:fs/promises';
import { basename, resolve, sep } from 'node:path';
import type { Plugin, ResolvedConfig } from 'vite';
import { version as appVersion } from './package.json';

const chunkName = 'owl-tft-ui';
const prefix = 'assets/tft-optional/';
const descriptor = 'tft-ui-manifest.json';
const files = [
  'TftShopLuckPanel.tsx', 'TftShopEvidenceSummary.tsx', 'tftAugmentReplayEvents.ts',
  'tftShopTwoStar.ts', 'tftReviewPresentation.ts',
  'tftContentReference.ts', 'useTftContentReference.ts',
  'TftAugmentTools.tsx', 'TftBoardVisuals.tsx', 'tftBoardAssetPaths.ts', 'TftDesktopCompanionSettings.tsx', 'tftDesktopPlannerShortcut.ts', 'TftLibrarySummary.tsx', 'TftTraitInfoBadge.tsx', 'TftTraitEffectTable.tsx', 'tftOfficialTraitReference.ts', 'tftSet19EffectDetails.ts',
];
const normalized = (id: string) => id.replaceAll('\\', '/').split('?')[0];
const isFeature = (id: string) => files.some(file => normalized(id).endsWith(`/src/components/${file}`)) ||
  normalized(id).endsWith('/tft-ui-package.css');

export function optionalTftSources(): Plugin {
  return {
    name: 'owlrec-tft-source-boundary',
    apply: 'build',
    enforce: 'pre',
    transform(code, id) {
      if (normalized(id).endsWith('/src/components/TftAugmentTools.tsx')) {
        return `import '../../tft-ui-package.css';\n${code}`;
      }
      if (normalized(id).endsWith('/src/styles/theme.css')) {
        const start = '@import "tailwindcss";';
        if (!code.includes(start)) this.error('Check the base Tailwind source boundary after changing theme.css.');
        return code.replace(start, ['@import "tailwindcss" source(none);', '@source "../";',
          ...files.map(file => `@source not "../components/${file}";`)].join('\n'));
      }
    },
  };
}

export const optionalTftOutput = {
  onlyExplicitManualChunks: true,
  manualChunks(id: string) { return isFeature(id) ? chunkName : undefined; },
  chunkFileNames({ name }: { name: string }) {
    return (name === chunkName ? prefix : 'assets/') + '[name]-[hash].js';
  },
  assetFileNames({ names }: { names: string[] }) {
    return (names.some(name => name === `${chunkName}.css`) ? prefix : 'assets/') + '[name]-[hash][extname]';
  },
};

const sha256 = (bytes: Buffer) => createHash('sha256').update(bytes).digest('hex');
const assetName = /^owl-tft-ui-[A-Za-z0-9_-]+\.(js|css)$/;

export function optionalTftBundle(): Plugin {
  let config: ResolvedConfig;
  let packageFiles = new Map<string, Buffer>();
  return {
    name: 'owlrec-tft-optional-package',
    apply: 'build',
    enforce: 'post',
    configResolved(value) { config = value; },
    generateBundle: {
      order: 'post',
      async handler(_options, bundle) {
        packageFiles = new Map();
        const picked = new Set<string>();
        const packedModules = new Set<string>();
        for (const [path, item] of Object.entries(bundle)) {
          const feature = item.type === 'chunk' && Object.keys(item.modules).some(isFeature);
          if (feature && !path.startsWith(prefix)) this.error(`TFT feature escaped the optional bundle: ${path}`);
          if (path.startsWith(prefix)) {
            picked.add(path);
            if (item.type === 'chunk') for (const id of Object.keys(item.modules)) packedModules.add(normalized(id));
          }
        }
        for (const file of files) {
          if (![...packedModules].some(id => id.endsWith(`/src/components/${file}`))) {
            this.error(`Expected TFT feature absent from optional chunk: ${file}`);
          }
        }
        // The plugin group may depend on base helpers, but never the other way around except at explicit lazy entrances.
        for (const [path, item] of Object.entries(bundle)) {
          if (item.type !== 'chunk' || picked.has(path)) continue;
          if (item.imports.some(file => picked.has(file))) this.error(`Eager TFT dependency in base module ${path}`);
        }
        const index = bundle['index.html'];
        if (index?.type !== 'asset' || String(index.source).includes(prefix)) this.error('Optional resource leaked into base HTML preload.');
        for (const path of [...picked].sort()) {
          const item = bundle[path];
          const file = basename(path);
          if (path !== `${prefix}${file}` || !assetName.test(file)) this.error(`Unexpected TFT optional asset ${path}`);
          const bytes = Buffer.from(item.type === 'asset' ? item.source : item.code);
          if (bytes.length === 0 || bytes.length > 5_000_000) this.error(`Invalid TFT optional asset size: ${path}`);
          packageFiles.set(file, bytes);
          delete bundle[path];
        }
        if (packageFiles.size !== 2 || ![...packageFiles.keys()].some(file => file.endsWith('.js')) ||
          ![...packageFiles.keys()].some(file => file.endsWith('.css'))) {
          this.error('Expected one optional TFT JS chunk and one CSS asset. Review the split before changing the inventory.');
        }
        const manifest = Buffer.from(JSON.stringify({ schema: 1, appVersion, files: [...packageFiles].map(([file, bytes]) => ({
          path: `${prefix}${file}`,
          resource: `OwlRec.TftUi.Asset.${file}`,
          contentType: file.endsWith('.css') ? 'text/css; charset=utf-8' : 'text/javascript; charset=utf-8',
          size: bytes.length,
          sha256: sha256(bytes),
        })) }) + '\n');
        packageFiles.set('manifest.json', manifest);
        // Native serves the static application from an exact set, not from a virtual-host
        // folder mapping (which would preempt WebResourceRequested for optional resources).
        for (const path of Object.keys(bundle)) {
          if (path !== 'index.html' && !/^assets\/(?:(?:index|dices)-[A-Za-z0-9_-]{8,32}\.js|index-[A-Za-z0-9_-]{8,32}\.css)$/.test(path)) {
            this.error(`Unreviewed base resource path: ${path}`);
          }
        }
        const publicDir = resolve(config.root, 'public');
        const publicNames = await readdir(publicDir);
        if (publicNames.length !== 1 || publicNames[0] !== 'owlrec-logo.png') this.error('Unreviewed base public assets.');
        this.emitFile({ type: 'asset', fileName: descriptor, source: manifest });
      },
    },
    async writeBundle() {
      const out = resolve(config.root, process.env.OWLREC_TFT_UI_OUT_DIR ?? '../../dist/tft-ui-package');
      const base = resolve(config.root, config.build.outDir);
      const releaseDist = resolve(config.root, '../../dist');
      if (!out.startsWith(releaseDist + sep) || out === base || out.startsWith(base + sep) || base.startsWith(out + sep)) {
        this.error('TFT optional staging must be separate from base wwwroot.');
      }
      // The descriptor selects only files from this invocation; previous content-addressed files are never embedded.
      await mkdir(out, { recursive: true });
      if (!(await lstat(out)).isDirectory() || !(await realpath(out)).startsWith((await realpath(releaseDist)) + sep)) {
        this.error('Invalid TFT staging directory.');
      }
      const selected = resolve(out, sha256(packageFiles.get('manifest.json')!));
      await mkdir(selected, { recursive: true });
      if (!(await lstat(selected)).isDirectory() || (await realpath(selected)) !== resolve(await realpath(out), basename(selected))) {
        this.error('Invalid content-addressed TFT staging directory.');
      }
      for (const [file, bytes] of packageFiles) {
        const target = resolve(selected, file);
        try { await writeFile(target, bytes, { flag: 'wx' }); }
        catch (error) {
          if ((error as NodeJS.ErrnoException).code !== 'EEXIST') throw error;
          const existing = await lstat(target);
          if (!existing.isFile() || existing.size !== bytes.length || sha256(await readFile(target)) !== sha256(bytes)) throw error;
        }
      }
    },
  };
}
