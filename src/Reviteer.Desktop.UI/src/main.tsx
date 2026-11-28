import '@fontsource/ibm-plex-sans/400.css';
import '@fontsource/ibm-plex-sans/500.css';
import '@fontsource/ibm-plex-sans/600.css';
import '@fontsource/ibm-plex-sans-arabic/400.css';
import '@fontsource/ibm-plex-sans-arabic/500.css';
import '@fontsource/ibm-plex-sans-arabic/600.css';
import '@fontsource/ibm-plex-mono/400.css';
import '@fontsource/ibm-plex-mono/500.css';
import '@fontsource/ibm-plex-mono/600.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { QueryClientProvider } from '@tanstack/react-query';
import './shared/theme/tokens.css';
import './shared/i18n/i18n';
import { queryClient } from './shared/query/queryClient';
import { applyTheme } from './shared/theme/applyTheme';
import { applyLocaleToDocument, useShellStore } from './shared/stores/useShellStore';
import { App } from './App';

const initialState = useShellStore.getState();
applyTheme(initialState.theme);
applyLocaleToDocument(initialState.locale);

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <App />
    </QueryClientProvider>
  </StrictMode>,
);
