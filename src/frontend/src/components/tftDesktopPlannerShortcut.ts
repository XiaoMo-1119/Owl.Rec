type ShortcutKeyEvent = Pick<KeyboardEvent,
  'key' | 'code' | 'ctrlKey' | 'altKey' | 'shiftKey' | 'metaKey' | 'isComposing' | 'getModifierState'>;

const punctuation: Record<string, string> = {
  ';': 'Semicolon', ':': 'Semicolon', '=': 'Equal', '+': 'Equal', ',': 'Comma', '<': 'Comma',
  '-': 'Minus', '_': 'Minus', '.': 'Period', '>': 'Period', '/': 'Slash', '?': 'Slash',
  '`': 'Backquote', '~': 'Backquote', '[': 'BracketLeft', '{': 'BracketLeft', '\\': 'Backslash', '|': 'Backslash',
  ']': 'BracketRight', '}': 'BracketRight', "'": 'Quote', '"': 'Quote',
};
const namedKeys: Record<string, string> = {
  ' ': 'Space', Enter: 'Enter', Backspace: 'Backspace', Delete: 'Delete', Insert: 'Insert', Home: 'Home', End: 'End',
  PageUp: 'PageUp', PageDown: 'PageDown', ArrowLeft: 'Left', ArrowUp: 'Up', ArrowRight: 'Right', ArrowDown: 'Down',
};

// The host is authoritative about Windows safety/conflicts. This only converts an explicitly
// captured browser event to a key token, using the printable label rather than a US letter position.
export function capturePlannerShortcut(event: ShortcutKeyEvent):
  { kind: 'key'; shortcut: string } | { kind: 'cancel' | 'tab' | 'modifier' | 'invalid' } {
  const { key, code } = event;
  if (key === 'Tab') return { kind: 'tab' };
  if (key === 'Escape') return { kind: 'cancel' };
  if (['Control', 'Shift', 'Alt', 'Meta'].includes(key)) return { kind: 'modifier' };
  if (event.metaKey || event.isComposing || event.getModifierState('AltGraph')) return { kind: 'invalid' };

  let token: string | undefined;
  if (/^Numpad[0-9]$/.test(code) && /^[0-9]$/.test(key) || /^Numpad(Add|Subtract|Multiply|Divide|Decimal)$/.test(code)) {
    token = code.replace('Numpad', 'NumPad');
  } else if (/^[a-z0-9]$/i.test(key) || /^F([1-9]|1\d|2[0-4])$/.test(key)) {
    token = key.toUpperCase();
  } else if (/^Digit[0-9]$/.test(code) && '!@#$%^&*()'.includes(key) && key.length === 1) {
    token = code.slice(-1);
  } else {
    token = Object.hasOwn(namedKeys, key) ? namedKeys[key] : Object.hasOwn(punctuation, key) ? punctuation[key] : undefined;
  }
  if (!token) return { kind: 'invalid' };
  return { kind: 'key', shortcut: `${event.ctrlKey ? 'Ctrl+' : ''}${event.altKey ? 'Alt+' : ''}${event.shiftKey ? 'Shift+' : ''}${token}` };
}
