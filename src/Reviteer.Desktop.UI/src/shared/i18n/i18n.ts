import i18n from 'i18next';
import { initReactI18next } from 'react-i18next';
import { applyLocaleToDocument, useShellStore } from '@/shared/stores/useShellStore';
import en from './locales/en.json';
import ar from './locales/ar.json';

const initialLocale = useShellStore.getState().locale;
applyLocaleToDocument(initialLocale);

void i18n.use(initReactI18next).init({
  resources: {
    en: { translation: en },
    ar: { translation: ar },
  },
  lng: initialLocale,
  fallbackLng: 'en',
  initImmediate: false,
  interpolation: {
    escapeValue: false,
  },
});

useShellStore.subscribe((state, prevState) => {
  if (state.locale !== prevState.locale) {
    applyLocaleToDocument(state.locale);
    if (i18n.language !== state.locale) {
      void i18n.changeLanguage(state.locale);
    }
  }
});

export default i18n;
