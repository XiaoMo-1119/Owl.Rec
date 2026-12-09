import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import App from './App';
import { OwlHoverTips } from './components/OwlHoverTips';
import './styles/theme.css';

// Block Tab focus traversal across the app, including React portals and the
// separate review window. Leave modified shortcuts and other keys untouched.
window.addEventListener('keydown', (event) => {
  if (event.key !== 'Tab' || event.altKey || event.ctrlKey || event.metaKey) return;
  event.preventDefault();
  event.stopImmediatePropagation();
}, true);

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
    <OwlHoverTips />
  </StrictMode>
);
