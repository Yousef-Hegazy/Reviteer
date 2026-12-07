import { screen } from '@testing-library/react';
import { expect } from 'vitest';

/**
 * Accessibility smoke check without axe (axe-core is MPL-2.0, outside the
 * MIT/Apache-2.0/BSD-3/Boost allowlist). Asserts that every control exposed to
 * assistive tech through testing-library's role queries has a non-empty name.
 */
const INTERACTIVE_ROLES = ['button', 'link', 'textbox', 'combobox', 'tab', 'checkbox', 'switch'] as const;

function nameOf(el: HTMLElement): string {
  const doc = el.ownerDocument;
  const labelledBy = el.getAttribute('aria-labelledby');
  if (labelledBy) {
    const text = labelledBy
      .split(/\s+/)
      .map((id) => doc.getElementById(id)?.textContent ?? '')
      .join(' ')
      .trim();
    if (text) return text;
  }
  const ariaLabel = el.getAttribute('aria-label')?.trim();
  if (ariaLabel) return ariaLabel;
  if (el.id) {
    const label = doc.querySelector(`label[for="${CSS.escape(el.id)}"]`)?.textContent?.trim();
    if (label) return label;
  }
  return (el.textContent ?? '').trim() || el.getAttribute('title')?.trim() || '';
}

/** Fails with the offending role when any visible interactive control has no accessible name. */
export function expectNamedControls(): void {
  for (const role of INTERACTIVE_ROLES) {
    for (const el of screen.queryAllByRole(role)) {
      expect(nameOf(el), `${role} without an accessible name`).not.toBe('');
    }
  }
}
