import '@/shared/i18n/i18n';
import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { WarningSummary } from '@/features/project-import/components/WarningSummary';
import { groupWarnings } from '@/features/project-import/warningGroups';

const items = {
  'Unmapped layer: A': { code: 'unmapped_layer', message: 'Unmapped layer: A', subject: 'A' },
  'Unmapped layer: B': { code: 'unmapped_layer', message: 'Unmapped layer: B', subject: 'B' },
  'Unhosted opening: D1 (source: x)': { code: 'unhosted_opening', message: 'Unhosted opening: D1 (source: x)', subject: 'D1' },
};

describe('warning grouping (FE-10)', () => {
  it('groups by host code, not message text', () => {
    const groups = groupWarnings(['Unmapped layer: A', 'مختلف تماما', 'Unmapped layer: B'], items);
    expect(groups[0]).toMatchObject({ code: 'unmapped_layer' });
    expect(groups[0].warnings).toHaveLength(2);
    expect(groups[1].code).toBe('other');
  });

  it('does not group a message by its English prefix when the host sent no code', () => {
    const groups = groupWarnings(['Unmapped layer: Z'], {});
    expect(groups).toHaveLength(1);
    expect(groups[0].code).toBe('other');
  });

  it('shows top groups with counts and opens the full list in a sheet', () => {
    render(<WarningSummary warnings={Object.keys(items)} items={items} />);
    expect(screen.getByTestId('warning-summary')).toBeInTheDocument();
    expect(screen.getByText('2 unmapped layers')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /View all \(3\)/ }));
    expect(screen.getByText('Conversion warnings')).toBeInTheDocument();
    expect(screen.getByText('Layer not mapped: A')).toBeInTheDocument();
  });
});
