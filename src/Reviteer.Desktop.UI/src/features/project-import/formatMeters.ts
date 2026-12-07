/** Formats a millimetre length as localized metres, e.g. "3.00 m" (en) or "٣٫٠٠ م" (ar). */
export function formatMeters(valueMm: number, locale: string): string {
  return new Intl.NumberFormat(locale, {
    style: 'unit',
    unit: 'meter',
    unitDisplay: 'short',
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  }).format(valueMm / 1000);
}
