import test from 'node:test';
import assert from 'node:assert/strict';
import { capturePlannerShortcut } from '../src/components/tftDesktopPlannerShortcut.ts';

const key = (key, code, flags = {}, altGraph = false) => ({ key, code,
  ctrlKey: false, altKey: false, shiftKey: false, metaKey: false, isComposing: false,
  getModifierState: (state) => state === 'AltGraph' && altGraph,
  ...flags,
});

test('direct keys and chord order preserve layout labels and numpad distinctions', () => {
  assert.deepEqual(capturePlannerShortcut(key('F10', 'F10')), { kind: 'key', shortcut: 'F10' });
  assert.deepEqual(capturePlannerShortcut(key('q', 'KeyA', { ctrlKey: true, shiftKey: true, altKey: true })),
    { kind: 'key', shortcut: 'Ctrl+Alt+Shift+Q' });
  assert.deepEqual(capturePlannerShortcut(key('8', 'Numpad8', { ctrlKey: true })), { kind: 'key', shortcut: 'Ctrl+NumPad8' });
  assert.deepEqual(capturePlannerShortcut(key('+', 'Equal', { ctrlKey: true, shiftKey: true })), { kind: 'key', shortcut: 'Ctrl+Shift+Equal' });
});

test('Esc cancels; Tab stays distinguishable so the editor can keep standard keyboard traversal', () => {
  assert.deepEqual(capturePlannerShortcut(key('Escape', 'Escape')), { kind: 'cancel' });
  assert.deepEqual(capturePlannerShortcut(key('Tab', 'Tab', { shiftKey: true })), { kind: 'tab' });
  assert.deepEqual(capturePlannerShortcut(key('Control', 'ControlLeft', { ctrlKey: true })), { kind: 'modifier' });
});

test('Windows shortcuts and IME/dead keys do not produce a saved chord', () => {
  assert.deepEqual(capturePlannerShortcut(key('F10', 'F10', { metaKey: true })), { kind: 'invalid' });
  assert.deepEqual(capturePlannerShortcut(key('Process', 'KeyA', { isComposing: true })), { kind: 'invalid' });
  assert.deepEqual(capturePlannerShortcut(key('Dead', 'Backquote')), { kind: 'invalid' });
  assert.deepEqual(capturePlannerShortcut(key('z', 'KeyZ', { ctrlKey: true, altKey: true }, true)), { kind: 'invalid' });
});
