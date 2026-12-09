# Owl.Rec organized installation

- One self-contained Windows setup. The app executable, DLLs, resources, and web UI are under <InstallDir>/app.
- The default recording directory, FFmpeg tools, and optional TFT plugin remain under the same installation root. User settings, library database, and caches retain their existing LocalAppData location. Custom recording paths are not changed.
- Existing flat installs use Setup once, over the same directory, without uninstalling first. This updates the supplied Start menu/desktop shortcuts and keeps user data. A manually pinned shortcut to the old executable may need to be pinned again.
- Pre-transition update clients can still apply the bridge release as a flat incremental update. After that bridge, Setup is selected automatically for the next newer release if there is still a flat install and a Setup asset. Opening that bridge's Setup manually also migrates without waiting. Organized installs continue incremental updates.
- Setup moves only known flat program files whose bytes match the pinned old release inventory to .owlrec-retired. It never removes entire directories. Unknown or modified files stay in place. Future incremental updates remove retired DLLs only if their bytes match the previous program inventory; rollback restores them if update/restart fails.
- Files under app are the update payload's address space. Do not add the app prefix to delta or patch entries. Keep the optional TFT package and its protected hash validation separate from the base payload.

Owl.Rec v1.0.0 requires downloading and running the full installer. Setup retains the previous install folder by default so its Videos directory stays in place. The stable update feed and staging area are separate from the old beta. Existing settings, library and signed plugin contracts retain compatible internal identifiers.
