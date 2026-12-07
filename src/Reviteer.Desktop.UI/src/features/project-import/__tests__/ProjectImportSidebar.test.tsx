import '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { AmberExceptionDrawer } from '@/features/preflight-exceptions/components/AmberExceptionDrawer';
import { PreflightStatusTrigger } from '@/features/preflight-exceptions/components/PreflightStatusTrigger';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { ProjectImportSidebar } from '@/features/project-import/components/ProjectImportSidebar';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { previewFixture } from '@/features/viewport-3d/api/previewFixture';
import { useViewportModelQuery } from '@/features/viewport-3d/api/useViewportModelQuery';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { TooltipProvider } from '@/shared/ui/tooltip';
import { classifyWarnings } from '@/features/project-import/__tests__/warningFixtures';

if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class ResizeObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}

function ViewportProbe() {
  const { data } = useViewportModelQuery();
  return <div data-testid="viewport-probe">{data ? data.rawCadGraph.entities[0]?.id ?? 'loaded' : 'empty'}</div>;
}

function renderSidebar(withDrawer = false, client = createQueryClient()) {
  return {
    client,
    ...render(
      <DirectionProvider dir="ltr">
        <QueryClientProvider client={client}>
          <TooltipProvider>
            <ProjectImportSidebar />
            {withDrawer && (
              <>
                <ViewportProbe />
                <PreflightStatusTrigger />
                <AmberExceptionDrawer />
              </>
            )}
          </TooltipProvider>
        </QueryClientProvider>
      </DirectionProvider>,
    ),
  };
}

function localBuildReply(
  method: string,
  payload: unknown,
  jobId = 'job-local-sidebar',
  warnings: string[] = [],
  partial = false,
) {
  const request = (payload ?? {}) as Record<string, unknown>;
  const intentId = String(request.intentId ?? 'intent-local-sidebar');
  const revision = 11;
  const fingerprint = 'sidebar-fingerprint-11';

  if (method === 'conversion.build.review') {
    return {
      intentId,
      revision,
      fingerprint,
      hasPartialContent: partial,
      outputExists: false,
      hasBuildApproval: false,
      overwriteApproved: false,
      partialExportApproved: false,
    };
  }
  if (method === 'conversion.build.approve' || method === 'conversion.build.partialExportConsent') {
    return {
      intentId,
      approvedRevision: revision,
      approvedFingerprint: fingerprint,
      overwriteApproved: request.overwriteExisting === true,
      partialExportApproved: method === 'conversion.build.partialExportConsent',
    };
  }
  if (method === 'conversion.build.startApproved') {
    return {
      intentId,
      jobId,
      status: 'Accepted',
      approvedRevision: revision,
      approvedFingerprint: fingerprint,
      deduplicated: false,
    };
  }
  if (method === 'conversion.build.status') {
    return {
      jobId,
      status: 'Completed',
      outcomeKind: partial ? 'Partial' : 'Succeeded',
      progressPercent: 100,
      currentStage: 'Complete',
      totalPlanned: 2,
      totalCreated: partial ? 1 : 2,
      totalSkipped: partial ? 1 : 0,
      committedCounts: [],
      outputAvailable: true,
      outputFileExistsOnDisk: true,
      warnings,
      errors: [],
      warningsTruncated: false,
      errorsTruncated: false,
    };
  }
  return undefined;
}

const MAPPED_DIAGNOSTICS = {
  readyCount: 2,
  amberCount: 0,
  redCount: 0,
  items: [
    {
      id: 'w-1-0',
      elementId: 'w-1',
      cadLayer: 'A-WALL-TEMP',
      severity: 'green',
      reasonCode: 'READY',
      suggestedCategory: 'Walls',
      suggestedFamily: 'Basic Wall: Exterior 200mm',
      levelName: 'Level 01 Ground',
      defaultHeightMm: 3200,
      defaultSillMm: 0,
    },
    {
      id: 'c-1-1',
      elementId: 'c-1',
      cadLayer: 'S-COLM',
      severity: 'green',
      reasonCode: 'READY',
      suggestedCategory: 'Columns',
      suggestedFamily: 'Concrete-Rectangular-Column 400x400',
      levelName: 'Level 01 Ground',
      defaultHeightMm: 3200,
      defaultSillMm: 0,
    },
  ],
};

const UNMAPPED_DIAGNOSTICS = {
  readyCount: 0,
  amberCount: 2,
  redCount: 0,
  items: [
    {
      id: 'w-1-0',
      elementId: 'w-1',
      cadLayer: 'A-WALL-TEMP',
      severity: 'amber',
      reasonCode: 'UNMAPPED_LAYER',
      suggestedCategory: 'Walls',
      suggestedFamily: '',
      levelName: 'Level 01 Ground',
      defaultHeightMm: 3200,
      defaultSillMm: 0,
    },
    {
      id: 'c-1-1',
      elementId: 'c-1',
      cadLayer: 'S-COLM',
      severity: 'amber',
      reasonCode: 'UNMAPPED_LAYER',
      suggestedCategory: 'Columns',
      suggestedFamily: '',
      levelName: 'Level 01 Ground',
      defaultHeightMm: 3200,
      defaultSillMm: 0,
    },
  ],
};

/** Shared IPC fake for the unmapped-layer flow; `state.mapped` flips once overrides are applied. */
function layerMapperReply(
  method: string,
  payload: unknown,
  state: { mapped: boolean },
  onStart: (payload: unknown) => void,
) {
  if (method === 'profiles.list') {
    throw new Error("No browser mock registered for IPC method 'profiles.list'.");
  }
  if (method === 'conversion.validate') {
    return {
      valid: true,
      warnings: state.mapped ? [] : ['Unmapped layer: A-WALL-TEMP', 'Unmapped layer: S-COLM'],
      warningItems: classifyWarnings(state.mapped ? [] : ['Unmapped layer: A-WALL-TEMP', 'Unmapped layer: S-COLM']),
      errors: [],
      revision: 11,
      fingerprint: 'sidebar-fingerprint-11',
    };
  }
  if (method === 'conversion.getPreview') return previewFixture;
  if (method === 'preflight.getDiagnostics') return state.mapped ? MAPPED_DIAGNOSTICS : UNMAPPED_DIAGNOSTICS;
  if (method === 'preflight.applyOverrides') {
    state.mapped = true;
    return true;
  }
  if (method === 'conversion.build.startApproved') onStart(payload);
  const buildReply = localBuildReply(method, payload, 'job-unlocked');
  if (buildReply !== undefined) return buildReply;
  return true;
}

async function dropMultiLayerPlanAndValidate() {
  fireEvent.drop(screen.getByTestId('cad-dropzone'), {
    dataTransfer: {
      files: [new File(['dwg'], 'MultiLayer.dwg', { type: 'application/octet-stream' })],
    },
  });
  expect(await screen.findByText('MultiLayer.dwg')).toBeInTheDocument();
  await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());
  fireEvent.click(screen.getByRole('button', { name: /Validate/i }));
  expect(await screen.findByText(/No layers are mapped to Revit elements yet/i)).toBeInTheDocument();
}

/** IPC fake for the clean DWG/XREF conversion flow. */
function dwgConversionReply(method: string, payload: unknown) {
  if (method === 'profiles.list') {
    throw new Error("No browser mock registered for IPC method 'profiles.list'.");
  }
  if (method === 'conversion.validate') {
    return { valid: true, warnings: [], errors: [], revision: 11, fingerprint: 'sidebar-fingerprint-11' };
  }
  if (method === 'preflight.getDiagnostics') {
    return { readyCount: 2, amberCount: 0, redCount: 0, items: [] };
  }
  const buildReply = localBuildReply(method, payload, 'job-ui-1', ['2 CAD hatch layers defaulted']);
  if (buildReply !== undefined) return buildReply;
  return true;
}

function dropDwgAndXref() {
  fireEvent.drop(screen.getByTestId('cad-dropzone'), {
    dataTransfer: {
      files: [
        new File(['dwg-bytes'], 'Ground_Floor_Plan.dwg', { type: 'application/octet-stream' }),
        new File(['xref'], 'XREF_Structural_Grid.dxf', { type: 'application/octet-stream' }),
      ],
    },
  });
}

interface InvalidationCounters {
  validationCalls: number;
  previewCalls: number;
  diagnosticsCalls: number;
  clearPreviewCalls: number;
  resetOverridesCalls: number;
  mapped: boolean;
}

function newInvalidationCounters(): InvalidationCounters {
  return {
    validationCalls: 0,
    previewCalls: 0,
    diagnosticsCalls: 0,
    clearPreviewCalls: 0,
    resetOverridesCalls: 0,
    mapped: false,
  };
}

/** IPC fake that tracks validation, preview, and diagnostics calls for remove and re-add flows. */
function invalidationReply(method: string, ctx: InvalidationCounters) {
  if (method === 'profiles.list') {
    throw new Error("No browser mock registered for IPC method 'profiles.list'.");
  }
  if (method === 'conversion.clearPreview') {
    ctx.clearPreviewCalls += 1;
    ctx.mapped = false;
    return true;
  }
  if (method === 'preflight.resetOverrides') {
    ctx.resetOverridesCalls += 1;
    return true;
  }
  if (method === 'conversion.validate') {
    ctx.validationCalls += 1;
    return {
      valid: true,
      warnings: ctx.mapped ? [] : ['Unmapped layer: A-WALL-TEMP'],
      warningItems: classifyWarnings(ctx.mapped ? [] : ['Unmapped layer: A-WALL-TEMP']),
      errors: [],
    };
  }
  if (method === 'conversion.getPreview') {
    ctx.previewCalls += 1;
    return previewFixture;
  }
  if (method === 'preflight.getDiagnostics') {
    ctx.diagnosticsCalls += 1;
    if (useProjectImportStore.getState().files.length === 0) {
      return { readyCount: 0, amberCount: 0, redCount: 0, items: [] };
    }
    return ctx.mapped
      ? {
          readyCount: 1,
          amberCount: 0,
          redCount: 0,
          items: [
            {
              id: 'w-1-0',
              elementId: 'w-1',
              cadLayer: 'A-WALL-TEMP',
              severity: 'green',
              reasonCode: 'READY',
              suggestedCategory: 'Walls',
              suggestedFamily: 'Basic Wall: Exterior 200mm',
              levelName: 'Level 1',
              defaultHeightMm: 3000,
              defaultSillMm: 0,
            },
          ],
        }
      : {
          readyCount: 0,
          amberCount: 1,
          redCount: 0,
          items: [
            {
              id: 'w-1-0',
              elementId: 'w-1',
              cadLayer: 'A-WALL-TEMP',
              severity: 'amber',
              reasonCode: 'UNMAPPED_LAYER',
              suggestedCategory: 'Walls',
              suggestedFamily: '',
              levelName: 'Level 1',
              defaultHeightMm: 3000,
              defaultSillMm: 0,
            },
          ],
        };
  }
  if (method === 'preflight.applyOverrides') {
    ctx.mapped = true;
    return true;
  }
  return true;
}

function dropDrawingFile() {
  fireEvent.drop(screen.getByTestId('cad-dropzone'), {
    dataTransfer: {
      files: [new File(['dwg'], 'Drawing-.dwg', { type: 'application/octet-stream' })],
    },
  });
}

describe('ProjectImportSidebar', () => {
  beforeEach(() => {
    usePreflightStore.getState().resetAll();
    usePreflightStore.setState({ drawerOpen: false, activeTier: 'tier1' });
    useProjectImportStore.setState({
      activeTab: 'import',
      isCollapsed: false,
      isRulesSheetOpen: false,
      files: [],
      selectedProfileId: 'riyadh-villa-sbc1101',
      outputPath: 'output/Reviteer_Model.rvt',
    });
    useProjectImportStore.getState().resetProgress();
    useBuildAuthorityStore.getState().reset();
    useGuidedSession.setState({ intent: null, selections: {} });
    useConversionMode.setState({ mode: 'advanced', language: 'en' });
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('keeps the primary action in a fixed dock after five answered clarifications', async () => {
    const questions = Array.from({ length: 5 }, (_, index) => ({
      version: 1,
      id: `question-${index + 1}`,
      order: index + 1,
      dependencyIds: [],
      prompt: `Clarification ${index + 1}`,
      options: [
        { id: 'accept', label: 'Use the detected value', action: 'Resolve', effect: 'KeepExistingMapping' },
        { id: 'verify', label: 'Verify the source', action: 'Verify', effect: 'Unverified' },
        { id: 'defer', label: 'Review in Advanced', action: 'Defer', effect: 'Unverified' },
      ],
      recommendedOptionId: 'accept',
      rationale: 'CAD evidence supports this choice.',
      evidenceIds: [`region-${index + 1}`],
      cardRevision: index + 1,
    }));
    const records = questions.map((question, index) => ({
      question,
      decisionId: `decision-${index + 1}`,
      cardRevision: index + 1,
      status: index === 4 ? 'VerificationPending' : 'Resolved',
      chosenOptionId: index === 4 ? 'verify' : 'accept',
    }));
    useProjectImportStore.setState({ validationRevision: 5, hostPreviewRevision: 5 });
    useGuidedSession.getState().setIntent({
      id: 'intent-sidebar-dock',
      revision: 5,
      provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
      complete: true,
    });
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'ai.guidedQuestions') {
        return {
          version: 1,
          intentId: 'intent-sidebar-dock',
          sequence: 5,
          previewRevision: 5,
          state: 'AdvancedRequired',
          reason: 'VerificationRequired',
          nextAction: 'ReviewInAdvanced',
          deliveryMode: 'Snapshot',
          questions: records,
          unresolvedDecisions: [{
            decisionId: 'decision-5',
            questionId: 'question-5',
            status: 'VerificationPending',
            reason: 'VerificationRequired',
          }],
          current: true,
          hasNewerState: false,
        };
      }
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      return true;
    });

    renderSidebar();

    const action = await screen.findByRole('button', { name: /Convert & Build/i });
    expect(await screen.findByRole('button', { name: /Completed history \(4\)/i })).toHaveAttribute('aria-expanded', 'false');
    expect(screen.getAllByRole('group', { name: /Clarification/ })).toHaveLength(1);
    const dock = screen.getByTestId('project-import-action-dock');
    const scrollBody = screen.getByTestId('project-import-scroll-body');
    expect(dock).toContainElement(action);
    expect(scrollBody).not.toContainElement(action);
    expect(dock).toHaveClass('shrink-0');
    expect(scrollBody).toHaveClass('overflow-y-auto');
  });

  it('keeps Audit enabled and routes its detail action to preflight review', async () => {
    renderSidebar();

    const auditTab = screen.getByRole('tab', { name: /Audit/i });
    expect(auditTab).toBeEnabled();
    fireEvent.click(auditTab);

    fireEvent.click(await screen.findByRole('button', { name: /Open Layer Mapper/i }));
    expect(usePreflightStore.getState().drawerOpen).toBe(true);
  });

  it('summarizes warnings by host code with counts and lists all of them in a sheet', () => {
    const warnings = [
      'Unmapped layer: A-WALL-EXT',
      'Unhosted opening: opening-000001',
      '2 CAD hatch layers defaulted',
    ];
    useProjectImportStore.setState({
      jobStatus: 'completed',
      percent: 100,
      warnings,
      warningItems: Object.fromEntries(classifyWarnings(warnings).map((w) => [w.message, w])),
    });

    renderSidebar();

    expect(screen.getByTestId('warning-summary')).toBeInTheDocument();
    expect(screen.getByText('1 unmapped layers')).toBeInTheDocument();
    expect(screen.queryByText('Layer not mapped: A-WALL-EXT')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /View all \(3\)/ }));

    expect(screen.getByText('Layer not mapped: A-WALL-EXT')).toBeInTheDocument();
    expect(screen.getByText('Opening opening-000001 has no host wall')).toBeInTheDocument();
    expect(screen.getByText('2 CAD hatch layers defaulted')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Review & Map/i })).toBeEnabled();
  });

  it('accepts dropped DWG/DXF files and shows status badges with profile metadata', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) =>
      dwgConversionReply(method, payload),
    );

    renderSidebar();
    dropDwgAndXref();

    expect(await screen.findByText('Ground_Floor_Plan.dwg')).toBeInTheDocument();
    expect(screen.getByText('XREF_Structural_Grid.dxf')).toBeInTheDocument();
    expect(screen.getByText('Ready')).toBeInTheDocument();
    expect(screen.getByText('XREF Linked')).toBeInTheDocument();

    // Profile metadata appears once without duplicated values
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());
    expect(screen.getByText('Starter_Metric.rte')).toBeInTheDocument();
  });

  it('runs Convert & Build for dropped DWG/DXF files through approval and surfaces warnings', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) =>
      dwgConversionReply(method, payload),
    );

    renderSidebar();
    dropDwgAndXref();
    expect(await screen.findByText('Ground_Floor_Plan.dwg')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));
    await waitFor(() => expect(useProjectImportStore.getState().jobStatus).toBe('validated'));
    fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));
    expect(await screen.findByRole('button', { name: 'Accept & Build in Revit' })).toBeEnabled();
    fireEvent.click(screen.getByRole('button', { name: 'Accept & Build in Revit' }));

    await waitFor(() => expect(screen.getByText('100%')).toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: /View all \(1\)/ }));
    expect(screen.getByText('2 CAD hatch layers defaulted')).toBeInTheDocument();
  });

  it('collapses and expands the sidebar cleanly', () => {
    renderSidebar();

    fireEvent.click(screen.getByRole('button', { name: 'Collapse sidebar' }));
    expect(screen.queryByTestId('cad-dropzone')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Expand sidebar' }));
    expect(screen.getByTestId('cad-dropzone')).toBeInTheDocument();
  });

  it('explains how to connect Revit instead of showing the pipe error', () => {
    useProjectImportStore.setState({jobStatus: 'failed', error: 'REVIT_NOT_CONNECTED'});
    renderSidebar();
    expect(screen.getByText('Revit 2027 isn’t connected yet')).toBeInTheDocument();
    expect(screen.getByText('Open Autodesk Revit 2027 on this PC.')).toBeInTheDocument();
    expect(screen.getByRole('button', {name: 'Check Connection / Retry'})).toBeInTheDocument();
    expect(screen.queryByText(/pipe/i)).not.toBeInTheDocument();
  });

  it('fills its resizable pane with wrapping inline banner and opens the Layer Mapper drawer from Review & Map', async () => {
    const state = { mapped: false };
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) =>
      layerMapperReply(method, payload, state, () => {}),
    );

    renderSidebar(true);

    const sidebar = screen.getByLabelText('Project import');
    expect(sidebar.className).toContain('w-full');
    expect(sidebar.className).toContain('shrink-0');
    expect(sidebar.className).toContain('overflow-x-hidden');

    await dropMultiLayerPlanAndValidate();
    const noMappedText = screen.getByText(/No layers are mapped to Revit elements yet/i);
    expect(noMappedText.className).toContain('whitespace-normal');
    expect(noMappedText.className).toContain('break-words');

    fireEvent.click(screen.getByRole('button', { name: /View all/ }));
    fireEvent.click(screen.getByRole('button', { name: /2 unmapped layers — Review & Map/i }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog.className).toContain('right-0');
  });

  it('opens the review drawer instead of starting a build when nothing is ready, and the Exceptions badge opens it too', async () => {
    const state = { mapped: false };
    const startSpy = vi.fn();
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) =>
      layerMapperReply(method, payload, state, startSpy),
    );

    renderSidebar(true);
    await dropMultiLayerPlanAndValidate();

    fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(startSpy).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: /2 Exceptions/i }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
  });

  it('accepts suggested mappings, then builds once after the approved review', async () => {
    const state = { mapped: false };
    const startSpy = vi.fn();
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) =>
      layerMapperReply(method, payload, state, startSpy),
    );

    renderSidebar(true);
    await dropMultiLayerPlanAndValidate();

    fireEvent.click(screen.getByRole('button', { name: /2 Exceptions/i }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Accept Suggested Mappings' }));
    await waitFor(() => expect(screen.getByText('2 Ready')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));
    await waitFor(() => {
      expect(
        useBuildAuthorityStore.getState().review || useProjectImportStore.getState().jobStatus === 'validated',
      ).toBeTruthy();
    });
    if (!useBuildAuthorityStore.getState().review) {
      fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));
    }
    fireEvent.click(await screen.findByRole('button', { name: 'Accept & Build in Revit' }));
    await waitFor(() => expect(startSpy).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(useProjectImportStore.getState().jobStatus).toBe('completed'));
  });

  it('collapses repeated unhosted opening warnings into one counted group', () => {
    const warnings = [
      ...Array.from({ length: 8 }, (_, i) => `Unhosted opening: opening-00000${i + 1}`),
      '2 CAD hatch layers defaulted',
    ];
    useProjectImportStore.setState({
      jobStatus: 'completed',
      percent: 100,
      warnings,
      warningItems: Object.fromEntries(classifyWarnings(warnings).map((w) => [w.message, w])),
    });

    renderSidebar();

    expect(screen.getByText('8 openings without a wall')).toBeInTheDocument();
    expect(screen.getByText('1 defaults applied')).toBeInTheDocument();
    expect(screen.queryByText(/opening-000001/)).not.toBeInTheDocument();
  });

  it('shows explicit loading for delayed diagnostics and keeps validation separate from build success', async () => {
    let resolveDiagnostics: ((value: unknown) => void) | undefined;
    const startSpy = vi.fn(() => ({ id: 'job-delayed' }));

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'conversion.validate') {
        return {
          valid: true,
          warnings: ['Unmapped layer: A-WALL-TEMP'],
          warningItems: classifyWarnings(['Unmapped layer: A-WALL-TEMP']),
          errors: [],
        };
      }
      if (method === 'conversion.getPreview') {
        return previewFixture;
      }
      if (method === 'preflight.getDiagnostics') {
        return new Promise((resolve) => {
          resolveDiagnostics = resolve;
        });
      }
      if (method === 'conversion.start') {
        return startSpy();
      }
      return true;
    });

    renderSidebar(true);

    fireEvent.drop(screen.getByTestId('cad-dropzone'), {
      dataTransfer: {
        files: [new File(['dwg'], 'Delayed.dwg', { type: 'application/octet-stream' })],
      },
    });
    expect(await screen.findByText('Delayed.dwg')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));

    expect(await screen.findByText('Validation Status')).toBeInTheDocument();
    expect(screen.getByText('Validation complete — ready to review or build')).toBeInTheDocument();
    expect(screen.queryByText('Revit build succeeded')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Checking…' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /View all/ }));
    fireEvent.click(screen.getByRole('button', { name: /1 unmapped layers — Review & Map/i }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(screen.getAllByText('Loading pre-flight diagnostics…').length).toBeGreaterThan(0);
    expect(screen.queryByText('No matching exceptions.')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Accept & Build in Revit' })).toBeDisabled();

    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(startSpy).not.toHaveBeenCalled();

    resolveDiagnostics?.({
      readyCount: 0,
      amberCount: 1,
      redCount: 0,
      items: [
        {
          id: 'w-1-0',
          elementId: 'w-1',
          cadLayer: 'A-WALL-TEMP',
          severity: 'amber',
          reasonCode: 'UNMAPPED_LAYER',
          suggestedCategory: 'Walls',
          suggestedFamily: '',
          levelName: 'Level 1',
          defaultHeightMm: 3000,
          defaultSillMm: 0,
        },
      ],
    });

    await waitFor(() => expect(screen.getByText('1 Amber')).toBeInTheDocument());
    expect(screen.getByRole('button', { name: /A-WALL-TEMP ·/i })).toBeInTheDocument();
  });

  it('shows retryable error feedback when diagnostics fetch fails and recovers on retry', async () => {
    let failDiagnostics = true;

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'conversion.validate') {
        return {
          valid: true,
          warnings: ['Unmapped layer: A-WALL-TEMP'],
          warningItems: classifyWarnings(['Unmapped layer: A-WALL-TEMP']),
          errors: [],
        };
      }
      if (method === 'conversion.getPreview') {
        return previewFixture;
      }
      if (method === 'preflight.getDiagnostics') {
        if (failDiagnostics) {
          throw new Error('Host diagnostics unavailable');
        }
        return {
          readyCount: 0,
          amberCount: 1,
          redCount: 0,
          items: [
            {
              id: 'w-1-0',
              elementId: 'w-1',
              cadLayer: 'A-WALL-TEMP',
              severity: 'amber',
              reasonCode: 'UNMAPPED_LAYER',
              suggestedCategory: 'Walls',
              suggestedFamily: '',
              levelName: 'Level 1',
              defaultHeightMm: 3000,
              defaultSillMm: 0,
            },
          ],
        };
      }
      return true;
    });

    renderSidebar(true);

    fireEvent.drop(screen.getByTestId('cad-dropzone'), {
      dataTransfer: {
        files: [new File(['dwg'], 'Retry.dwg', { type: 'application/octet-stream' })],
      },
    });
    expect(await screen.findByText('Retry.dwg')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));

    expect(await screen.findByText('Could not load pre-flight diagnostics.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Diagnostics error' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Diagnostics error' }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(screen.getByText('Host diagnostics unavailable')).toBeInTheDocument();

    failDiagnostics = false;
    const retryButtons = screen.getAllByRole('button', { name: 'Retry' });
    fireEvent.click(retryButtons[retryButtons.length - 1]);

    await waitFor(() => expect(screen.getByText('1 Amber')).toBeInTheDocument());
    expect(screen.getByRole('button', { name: /A-WALL-TEMP ·/i })).toBeInTheDocument();
  });

  it('handles a genuinely clean validation result and builds from Accept & Build', async () => {
    const startSpy = vi.fn();

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'conversion.validate') {
        return { valid: true, warnings: [], errors: [], revision: 11, fingerprint: 'sidebar-fingerprint-11' };
      }
      if (method === 'conversion.getPreview') {
        return previewFixture;
      }
      if (method === 'preflight.getDiagnostics') {
        return {
          readyCount: 4,
          amberCount: 0,
          redCount: 0,
          items: [
            {
              id: 'w-1-0',
              elementId: 'w-1',
              cadLayer: 'A-WALL-EXT',
              severity: 'green',
              reasonCode: 'READY',
              suggestedCategory: 'Walls',
              suggestedFamily: 'Basic Wall: Exterior 200mm',
              levelName: 'Level 1',
              defaultHeightMm: 3000,
              defaultSillMm: 0,
            },
          ],
        };
      }
      if (method === 'conversion.build.startApproved') startSpy(payload);
      const buildReply = localBuildReply(method, payload, 'job-clean');
      if (buildReply !== undefined) return buildReply;
      return true;
    });

    renderSidebar(true);

    fireEvent.drop(screen.getByTestId('cad-dropzone'), {
      dataTransfer: {
        files: [new File(['dwg'], 'Clean.dwg', { type: 'application/octet-stream' })],
      },
    });
    expect(await screen.findByText('Clean.dwg')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));

    expect(await screen.findByText('Validation complete — ready to review or build')).toBeInTheDocument();
    expect(screen.queryByText('Revit build succeeded')).not.toBeInTheDocument();
    expect(await screen.findByText('4 Ready')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /0 Exceptions/i }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(screen.getByText('All elements are mapped and ready to build in Revit.')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Accept & Build in Revit' }));
    await waitFor(() => expect(startSpy).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(await screen.findByText('Revit build succeeded')).toBeInTheDocument();
    expect(screen.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '100');
  });

  it('blocks Accept & Build with zero buildable elements, keeps review usable, and submits once after mapping', async () => {
    let mapped = false;
    const startSpy = vi.fn();

    const invokeSpy = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'conversion.validate') {
        return {
          valid: true,
          warnings: mapped ? [] : ['Unmapped layer: A-WALL-TEMP'],
          warningItems: classifyWarnings(mapped ? [] : ['Unmapped layer: A-WALL-TEMP']),
          errors: [],
          revision: 11,
          fingerprint: 'sidebar-fingerprint-11',
        };
      }
      if (method === 'conversion.getPreview') {
        return previewFixture;
      }
      if (method === 'preflight.getDiagnostics') {
        return mapped
          ? {
              readyCount: 1,
              amberCount: 0,
              redCount: 0,
              items: [
                {
                  id: 'w-1-0',
                  elementId: 'w-1',
                  cadLayer: 'A-WALL-TEMP',
                  severity: 'green',
                  reasonCode: 'READY',
                  suggestedCategory: 'Walls',
                  suggestedFamily: 'Basic Wall: Exterior 200mm',
                  levelName: 'Level 1',
                  defaultHeightMm: 3000,
                  defaultSillMm: 0,
                },
              ],
            }
          : {
              readyCount: 0,
              amberCount: 1,
              redCount: 0,
              items: [
                {
                  id: 'w-1-0',
                  elementId: 'w-1',
                  cadLayer: 'A-WALL-TEMP',
                  severity: 'amber',
                  reasonCode: 'UNMAPPED_LAYER',
                  suggestedCategory: 'Walls',
                  suggestedFamily: '',
                  levelName: 'Level 1',
                  defaultHeightMm: 3000,
                  defaultSillMm: 0,
                },
              ],
            };
      }
      if (method === 'preflight.applyOverrides') {
        mapped = true;
        return true;
      }
      if (method === 'conversion.build.startApproved') startSpy(payload);
      const buildReply = localBuildReply(method, payload, 'job-mapped-once');
      if (buildReply !== undefined) return buildReply;
      return true;
    });

    renderSidebar(true);

    fireEvent.drop(screen.getByTestId('cad-dropzone'), {
      dataTransfer: {
        files: [new File(['dwg'], 'Mapped.dwg', { type: 'application/octet-stream' })],
      },
    });
    expect(await screen.findByText('Mapped.dwg')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));
    fireEvent.click(await screen.findByRole('button', { name: /View all/ }));
    fireEvent.click(await screen.findByRole('button', { name: /1 unmapped layers — Review & Map/i }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    await waitFor(() => expect(screen.getAllByText('0 Ready').length).toBeGreaterThan(0));

    // Zero buildable elements -> show blocking reason, do not submit, keep review usable
    fireEvent.click(screen.getByRole('button', { name: 'Accept & Build in Revit' }));
    expect(
      await screen.findByText(
        'No buildable Revit elements yet. Map at least one CAD layer to a Revit category before building.',
      ),
    ).toBeInTheDocument();
    expect(startSpy).not.toHaveBeenCalled();
    expect(screen.getByRole('dialog')).toBeInTheDocument();

    // Map layer -> Accept & Build submits exactly once even if clicked twice rapidly
    const acceptSuggested = screen.getByRole('button', { name: 'Accept Suggested Mappings' });
    expect(acceptSuggested).toBeEnabled();
    fireEvent.click(acceptSuggested);
    await waitFor(() => expect(screen.getAllByText('1 Ready').length).toBeGreaterThan(0));

    const acceptBuildBtn = screen.getByRole('button', { name: 'Accept & Build in Revit' });
    fireEvent.click(acceptBuildBtn);
    fireEvent.click(acceptBuildBtn);

    await waitFor(() => expect(startSpy).toHaveBeenCalledTimes(1));
    const authorityCalls = invokeSpy.mock.calls.filter(([method]) => String(method).startsWith('conversion.build.'));
    expect(authorityCalls.map(([method]) => method)).toEqual([
      'conversion.build.review',
      'conversion.build.approve',
      'conversion.build.startApproved',
      'conversion.build.status',
    ]);
    expect(authorityCalls.every(([, payload]) => !('outputPath' in (payload as Record<string, unknown>)))).toBe(true);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(await screen.findByText('Revit build succeeded')).toBeInTheDocument();
  });

  it('clears temporary mappings, selection, and preview on remove without calling resetOverrides', async () => {
    const ctx = newInvalidationCounters();
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => invalidationReply(method, ctx));

    renderSidebar(true);
    dropDrawingFile();
    expect(await screen.findByText('Drawing-.dwg')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));
    expect(await screen.findByRole('button', { name: /1 Exceptions/i })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByTestId('viewport-probe')).toHaveTextContent('w1'));

    // Apply temporary Tier 1 mapping, selection, and saved Tier 2 & Tier 3 settings
    act(() => {
      useViewportStore.getState().select('w-1');
      usePreflightStore.getState().updateTier2Settings({ gapHealingToleranceMm: 40 });
      usePreflightStore.getState().recordWallTypeDuplication({
        sourceWallType: 'Basic Wall: Exterior 200mm',
        newWallTypeName: 'Reviteer_Wall_250mm',
        thicknessMm: 250,
        profileName: 'Riyadh Najdi Studio',
      });
    });

    fireEvent.click(screen.getByRole('button', { name: /1 Exceptions/i }));
    fireEvent.click(await screen.findByRole('button', { name: 'Accept Suggested Mappings' }));
    await waitFor(() => expect(screen.getAllByText('1 Ready').length).toBeGreaterThan(0));
    expect(Object.keys(usePreflightStore.getState().overridesByElementId)).toHaveLength(1);

    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    // Remove drawing
    fireEvent.click(screen.getByRole('button', { name: 'Remove Drawing-.dwg' }));
    await waitFor(() => expect(screen.queryByText('Drawing-.dwg')).not.toBeInTheDocument());

    expect(ctx.clearPreviewCalls).toBe(1);
    expect(ctx.resetOverridesCalls).toBe(0);
    expect(screen.queryByText('Validation Status')).not.toBeInTheDocument();
    expect(screen.getByTestId('viewport-probe')).toHaveTextContent('empty');
    expect(useViewportStore.getState().selected).toBeNull();
    expect(useViewportStore.getState().highlights).toEqual({});
    expect(usePreflightStore.getState().overridesByElementId).toEqual({});
    expect(usePreflightStore.getState().tier2Settings.gapHealingToleranceMm).toBe(40);
    expect(usePreflightStore.getState().duplicatedWallTypes).toHaveLength(1);
  });

  it('revalidates the same path from scratch when re-added after remove', async () => {
    const ctx = newInvalidationCounters();
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => invalidationReply(method, ctx));

    renderSidebar(true);
    dropDrawingFile();
    expect(await screen.findByText('Drawing-.dwg')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));
    expect(await screen.findByRole('button', { name: /1 Exceptions/i })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Remove Drawing-.dwg' }));
    await waitFor(() => expect(screen.queryByText('Drawing-.dwg')).not.toBeInTheDocument());

    const prevValidationCalls = ctx.validationCalls;
    const prevPreviewCalls = ctx.previewCalls;
    const prevDiagnosticsCalls = ctx.diagnosticsCalls;

    // Re-add the exact same path and validate fresh
    dropDrawingFile();
    expect(await screen.findByText('Drawing-.dwg')).toBeInTheDocument();
    expect(screen.getByText('Pending check')).toBeInTheDocument();
    expect(screen.getByTestId('viewport-probe')).toHaveTextContent('empty');

    fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));
    expect(await screen.findByRole('button', { name: /1 Exceptions/i })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByTestId('viewport-probe')).toHaveTextContent('w1'));

    expect(ctx.resetOverridesCalls).toBe(0);
    expect(ctx.validationCalls).toBeGreaterThan(prevValidationCalls);
    expect(ctx.previewCalls).toBeGreaterThan(prevPreviewCalls);
    expect(ctx.diagnosticsCalls).toBeGreaterThan(prevDiagnosticsCalls);
  });

  it('invalidates prior state on replacement at the same path and ignores late Validate and override responses after removal', async () => {
    let resolveValidate: ((value: unknown) => void) | undefined;
    let resolveOverride: ((value: unknown) => void) | undefined;
    let validatePhase = 0;

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'conversion.validate') {
        validatePhase += 1;
        if (validatePhase !== 2) {
          return { valid: true, warnings: ['Unmapped layer: A-OLD'], warningItems: classifyWarnings(['Unmapped layer: A-OLD']), errors: [] };
        }
        return new Promise((resolve) => {
          resolveValidate = resolve;
        });
      }
      if (method === 'conversion.getPreview') {
        return previewFixture;
      }
      if (method === 'preflight.getDiagnostics') {
        return {
          readyCount: 0,
          amberCount: 1,
          redCount: 0,
          items: [
            {
              id: 'w-1-0',
              elementId: 'w-1',
              cadLayer: 'A-OLD',
              severity: 'amber',
              reasonCode: 'UNMAPPED_LAYER',
              suggestedCategory: 'Walls',
              suggestedFamily: '',
              levelName: 'Level 1',
              defaultHeightMm: 3000,
              defaultSillMm: 0,
            },
          ],
        };
      }
      if (method === 'preflight.applyOverrides') {
        return new Promise((resolve) => {
          resolveOverride = resolve;
        });
      }
      return true;
    });

    renderSidebar(true);

    // 1. Add and validate Drawing-.dwg
    fireEvent.drop(screen.getByTestId('cad-dropzone'), {
      dataTransfer: {
        files: [new File(['v1'], 'Drawing-.dwg', { type: 'application/octet-stream' })],
      },
    });
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));
    expect(await screen.findByRole('button', { name: /1 Exceptions/i })).toBeInTheDocument();

    // 2. Replace at the same path -> clears validation/preview/diagnostics
    fireEvent.drop(screen.getByTestId('cad-dropzone'), {
      dataTransfer: {
        files: [new File(['v2-updated-bytes'], 'Drawing-.dwg', { type: 'application/octet-stream' })],
      },
    });
    expect(await screen.findByText('Pending check')).toBeInTheDocument();
    expect(screen.getByTestId('viewport-probe')).toHaveTextContent('empty');

    // 3. Start late Validate and remove before it resolves
    fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));
    await waitFor(() => expect(resolveValidate).toBeDefined());

    act(() => {
      useProjectImportStore.getState().removeFile(useProjectImportStore.getState().files[0].id);
    });
    expect(useProjectImportStore.getState().jobStatus).toBe('idle');

    await act(async () => {
      resolveValidate?.({ valid: true, warnings: ['Late stale warning'], warningItems: classifyWarnings(['Late stale warning']), errors: [] });
    });
    await waitFor(() => {
      expect(useProjectImportStore.getState().jobStatus).toBe('idle');
    });
    expect(useProjectImportStore.getState().warnings).toEqual([]);
    expect(screen.queryByText('Late stale warning')).not.toBeInTheDocument();

    // 4. Start late override response and remove before it resolves
    fireEvent.drop(screen.getByTestId('cad-dropzone'), {
      dataTransfer: {
        files: [new File(['v3'], 'Drawing-.dwg', { type: 'application/octet-stream' })],
      },
    });
    expect(await screen.findByText('Pending check')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));
    fireEvent.click(await screen.findByRole('button', { name: /1 Exceptions/i }));
    const revForOverride = useProjectImportStore.getState().validationRevision;
    fireEvent.click(await screen.findByRole('button', { name: 'Accept Suggested Mappings' }));
    await waitFor(() => expect(resolveOverride).toBeDefined());

    act(() => {
      useProjectImportStore.getState().removeFile(useProjectImportStore.getState().files[0].id);
    });
    expect(useProjectImportStore.getState().validationRevision).toBeGreaterThan(revForOverride);

    await act(async () => {
      resolveOverride?.(true);
    });
    await waitFor(() => {
      expect(usePreflightStore.getState().overridesByElementId).toEqual({});
    });
    expect(useViewportStore.getState().highlights).toEqual({});
  });

  it('opens the review drawer when partial unknowns remain on Convert & Build and allows intentional partial build', async () => {
    const startSpy = vi.fn();

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'conversion.validate') {
        return { valid: true, warnings: ['Unmapped layer: HH'], warningItems: classifyWarnings(['Unmapped layer: HH']), errors: [] };
      }
      if (method === 'conversion.getPreview') {
        return previewFixture;
      }
      if (method === 'preflight.getDiagnostics') {
        return {
          readyCount: 5,
          amberCount: 2,
          redCount: 0,
          buildSummary: {
            levels: 2,
            walls: 4,
            doors: 0,
            windows: 0,
            columns: 1,
            floors: 0,
            rooms: 0,
            totalElements: 5,
            buildableGeometryCount: 5,
            missingCategories: ['Doors', 'Windows', 'Floors', 'Rooms'],
          },
          excludedSummary: { elementCount: 3, layers: ['TEXT'], regionCount: 1 },
          unknownLayers: [{ cadLayer: 'HH', elementCount: 2, suggestedCategory: 'Review' }],
          selectedRegionId: 'region-1',
          items: [
            {
              id: 'hh-1-0',
              elementId: 'hh-1',
              cadLayer: 'HH',
              severity: 'amber',
              reasonCode: 'UNMAPPED_LAYER',
              suggestedCategory: 'Review',
              suggestedFamily: '',
              levelName: 'Level 1',
              defaultHeightMm: 3000,
              defaultSillMm: 0,
            },
            {
              id: 'hh-2-1',
              elementId: 'hh-2',
              cadLayer: 'HH',
              severity: 'amber',
              reasonCode: 'UNMAPPED_LAYER',
              suggestedCategory: 'Review',
              suggestedFamily: '',
              levelName: 'Level 1',
              defaultHeightMm: 3000,
              defaultSillMm: 0,
            },
          ],
          regions: [
            {
              id: 'region-1',
              boundsMm: { minX: 0, maxX: 20000, minY: 25000, maxY: 45000 },
              elementCount: 7,
              activeCount: 7,
              excludedCount: 0,
              status: 'active',
              elementIds: ['hh-1', 'hh-2'],
              layers: ['WALLG', 'HH'],
              sampleText: 'GROUND FLOOR',
            },
            {
              id: 'region-2',
              boundsMm: { minX: 0, maxX: 15000, minY: 0, maxY: 15000 },
              elementCount: 3,
              activeCount: 0,
              excludedCount: 3,
              status: 'excluded',
              elementIds: ['r2-1'],
              layers: ['WALLG'],
              sampleText: 'FIRST FLOOR',
            },
          ],
        };
      }
      if (method === 'conversion.build.startApproved') startSpy(payload);
      const buildReply = localBuildReply(method, payload, 'job-partial-sidebar', [], true);
      if (buildReply !== undefined) return buildReply;
      return true;
    });

    renderSidebar(true);

    fireEvent.drop(screen.getByTestId('cad-dropzone'), {
      dataTransfer: {
        files: [new File(['dwg'], 'Partial.dwg', { type: 'application/octet-stream' })],
      },
    });
    expect(await screen.findByText('Partial.dwg')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));
    expect(await screen.findByText('5 Ready')).toBeInTheDocument();

    // Clicking Convert & Build opens review drawer first because ambiguous HH remains
    fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(startSpy).not.toHaveBeenCalled();

    expect(screen.getByText(/Selected plan: Region 1/i)).toBeInTheDocument();
    expect(screen.getByText('4 Walls')).toBeInTheDocument();
    expect(screen.getByText('1 Columns')).toBeInTheDocument();
    expect(screen.getByText('Missing: Doors, Windows, Floors, Rooms')).toBeInTheDocument();
    expect(screen.getByText('3 excluded')).toBeInTheDocument();
    expect(screen.getByText(/Partial output enabled/i)).toBeInTheDocument();
    expect(useViewportStore.getState().ambiguousLayers).toEqual(['HH']);

    fireEvent.click(screen.getByRole('button', { name: 'Accept & Build in Revit' }));
    await waitFor(() => expect(startSpy).toHaveBeenCalledTimes(1));
  });

  it('renders unknown outcome state cleanly without claiming build failed or succeeded', () => {
    useProjectImportStore.setState({
      jobStatus: 'unknown',
      outcomeKind: 'unknown',
      error: 'REVIT_OUTCOME_TIMEOUT',
      outputPath: 'D:/out/Drawing-_reviteer.rvt',
      outputFileExistsOnDisk: true,
    });
    renderSidebar();
    expect(screen.getByText('Revit build outcome unknown')).toBeInTheDocument();
    expect(screen.getByText(/Timed out waiting for Revit after sending the model/i)).toBeInTheDocument();
    expect(screen.getByText(/An output file is present at D:\/out\/Drawing-_reviteer\.rvt/i)).toBeInTheDocument();
  });

  it('handles Output Change cancel, selection, and retryable localized error on both intake and collision buttons', async () => {
    const previousSendMessage = window.external.sendMessage;
    window.external.sendMessage = vi.fn();

    let browseCall = 0;
    const startSpy = vi.fn();
    const initialOutput = 'D:/Downloads/Documents/Reviteer/Drawing-.rvt';
    const pickedOutput = 'D:/Folder With Spaces/مجلد عربي/Selected_Out.rvt';

    const invokeSpy = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'files.browseOutput') {
        browseCall += 1;
        if (browseCall === 1) return null; // Cancel preserves destination
        if (browseCall === 2) throw new Error('COM Save As failed'); // Picker error shows retryable alert
        if (browseCall === 3) return { path: pickedOutput, exists: false }; // Retry succeeds in intake
        throw new Error('Retryable build-section picker failure'); // Failure in BuildProgressSection
      }
      if (method === 'conversion.validate') {
        return { valid: true, warnings: [], errors: [], revision: 11, fingerprint: 'sidebar-fingerprint-11' };
      }
      if (method === 'preflight.getDiagnostics') {
        return { readyCount: 2, amberCount: 0, redCount: 0, items: [] };
      }
      if (method === 'conversion.build.startApproved') startSpy(payload);
      const buildReply = localBuildReply(method, payload, 'job-custom-output');
      if (buildReply !== undefined) return buildReply;
      throw new Error('browser fallback');
    });

    try {
      useProjectImportStore.setState({
        files: [{
          id: 'drawing::1',
          name: 'Drawing-.dwg',
          path: 'D:/Downloads/Documents/Reviteer/Drawing-.dwg',
          sizeBytes: 1523415,
          kind: 'dwg',
          role: 'primary',
          status: 'ready',
        }],
        outputPath: initialOutput,
        jobStatus: 'failed',
        error: 'OUTPUT_FILE_EXISTS',
      });

      renderSidebar();

      const changeButtons = screen.getAllByRole('button', { name: 'Change' });
      expect(changeButtons).toHaveLength(2);

      // 1. Cancel in CadIntakeSection preserves current destination
      fireEvent.click(changeButtons[0]);
      await waitFor(() => expect(browseCall).toBe(1));
      expect(useProjectImportStore.getState().outputPath).toBe(initialOutput);

      // 2. Failure in CadIntakeSection shows localized, retryable error
      fireEvent.click(changeButtons[0]);
      expect(await screen.findByText('Could not open the Save As dialog for the output Revit path.')).toBeInTheDocument();
      expect(screen.getByText('COM Save As failed')).toBeInTheDocument();

      // 3. Retry succeeds, displays new path, clears error, and clears OUTPUT_FILE_EXISTS
      fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
      await waitFor(() => expect(useProjectImportStore.getState().outputPath).toBe(pickedOutput));
      expect(screen.getByText(`Output: ${pickedOutput}`)).toBeInTheDocument();
      expect(screen.queryByText('Could not open the Save As dialog for the output Revit path.')).not.toBeInTheDocument();

      // 4. Subsequent build uses the newly selected output path
      fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));
      await waitFor(() => expect(useProjectImportStore.getState().jobStatus).toBe('validated'));
      fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));
      await waitFor(() => expect(useBuildAuthorityStore.getState().review).not.toBeNull());
      fireEvent.click(screen.getByRole('button', { name: 'Accept & Build in Revit' }));
      await waitFor(() => expect(startSpy).toHaveBeenCalledTimes(1));
      const authorityCalls = invokeSpy.mock.calls.filter(([method]) => String(method).startsWith('conversion.build.'));
      expect(authorityCalls.map(([method]) => method)).toEqual([
        'conversion.build.review',
        'conversion.build.review',
        'conversion.build.approve',
        'conversion.build.startApproved',
        'conversion.build.status',
      ]);
      expect(authorityCalls.every(([, payload]) => !('outputPath' in (payload as Record<string, unknown>)))).toBe(true);

      // 5. BuildProgressSection Change button also renders localized retryable error on failure
      act(() => {
        useProjectImportStore.setState({ jobStatus: 'failed', error: 'OUTPUT_FILE_EXISTS' });
      });
      await waitFor(() => expect(screen.getAllByRole('button', { name: 'Change' })).toHaveLength(2));
      const collisionChangeBtn = screen.getAllByRole('button', { name: 'Change' })[1];
      fireEvent.click(collisionChangeBtn);
      expect(await screen.findByText('Retryable build-section picker failure')).toBeInTheDocument();
    } finally {
      window.external.sendMessage = previousSendMessage;
    }
  });

  it('resets canvas, exception counts, selection, and file-bound drawers on remove-last, remove-one-of-many, and rapid re-add while preserving firm preferences', async () => {
    const previousSendMessage = window.external.sendMessage;
    window.external.sendMessage = vi.fn();

    let hostHasPreview = false;
    let previewCallsAfterRemoval = 0;
    let diagnosticsCallsAfterRemoval = 0;
    let trackingRemoval = false;

    const validatedDiagnostics = {
      readyCount: 6,
      amberCount: 1,
      redCount: 0,
      unknownLayers: [{ cadLayer: 'WALL', entityCount: 6, suggestedCategory: 'Walls', suggestedFamily: 'Generic - 200mm' }],
      items: [
        {
          id: 'item-1',
          elementId: 'el-1',
          cadLayer: 'WALL',
          category: 'Walls',
          severity: 'amber',
          reasonCode: 'UNMAPPED_LAYER',
          message: 'Unmapped layer: WALL',
          suggestedCategory: 'Walls',
          suggestedFamily: 'Generic - 200mm',
        },
      ],
    };

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'cad.inspectCoordination') {
        return {
          canBuild: true,
          requiresConfirmation: false,
          blockingReasons: [],
          warnings: [],
          summary: 'Ready',
          fileRoles: [],
          levelAssignments: [],
          units: { detectedUnit: 'mm', scaleToMm: 1 },
        };
      }
      if (method === 'conversion.validate') {
        hostHasPreview = true;
        return { valid: true, warnings: [], errors: [], revision: 1 };
      }
      if (method === 'conversion.clearPreview') {
        hostHasPreview = false;
        return true;
      }
      if (method === 'conversion.getPreview') {
        if (trackingRemoval) {
          previewCallsAfterRemoval += 1;
        }
        return hostHasPreview ? previewFixture : null;
      }
      if (method === 'preflight.getDiagnostics') {
        if (trackingRemoval) {
          diagnosticsCallsAfterRemoval += 1;
        }
        return hostHasPreview
          ? validatedDiagnostics
          : { readyCount: 0, amberCount: 0, redCount: 0, items: [] };
      }
      return true;
    });

    try {
      // Configure firm preferences before adding files
      useProjectImportStore.getState().selectProfile('ksa-commercial-metric');
      usePreflightStore.getState().updateTier2Settings({ gapHealingToleranceMm: 30 });

      renderSidebar(true);

      // 1. Add and validate Drawing-.dwg
      const { createQueuedCadFile } = await import('@/features/project-import/store/useProjectImportStore');
      act(() => {
        useProjectImportStore.getState().addFiles([
          createQueuedCadFile({ name: 'Drawing-.dwg', path: 'C:/cad/Drawing-.dwg', sizeBytes: 1500 })!,
        ]);
      });
      await waitFor(() => expect(screen.getByText('Drawing-.dwg')).toBeInTheDocument());
      fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));

      expect(await screen.findByRole('button', { name: /1 Exceptions/i })).toBeInTheDocument();
      await waitFor(() => expect(screen.getByTestId('viewport-probe')).toHaveTextContent('cad-w1'));

      // Open AmberExceptionDrawer and select an element
      fireEvent.click(screen.getByRole('button', { name: /1 Exceptions/i }));
      expect(usePreflightStore.getState().drawerOpen).toBe(true);
      act(() => {
        useViewportStore.getState().select('el-1');
      });

      // 2. Remove the last file after validation
      trackingRemoval = true;
      fireEvent.click(screen.getByRole('button', { name: 'Remove Drawing-.dwg', hidden: true }));

      await waitFor(() => {
        expect(screen.queryByText('Drawing-.dwg')).not.toBeInTheDocument();
      });
      expect(usePreflightStore.getState().drawerOpen).toBe(false);
      expect(useViewportStore.getState().selected).toBeNull();
      expect(screen.getByTestId('viewport-probe')).toHaveTextContent('empty');
      expect(screen.getByText('0 Ready')).toBeInTheDocument();
      expect(screen.getByText('0 Exceptions')).toBeInTheDocument();
      expect(previewCallsAfterRemoval).toBe(0);
      expect(diagnosticsCallsAfterRemoval).toBe(0);
      // Firm preferences preserved
      expect(useProjectImportStore.getState().selectedProfileId).toBe('ksa-commercial-metric');
      expect(usePreflightStore.getState().tier2Settings.gapHealingToleranceMm).toBe(30);

      // 3. Rapid re-add of the same path -> must require validation, not restore old preview/counts
      trackingRemoval = false;
      act(() => {
        useProjectImportStore.getState().addFiles([
          createQueuedCadFile({ name: 'Drawing-.dwg', path: 'C:/cad/Drawing-.dwg', sizeBytes: 1500 })!,
        ]);
      });
      expect(await screen.findByText('Pending check')).toBeInTheDocument();
      expect(screen.getByTestId('viewport-probe')).toHaveTextContent('empty');
      expect(usePreflightStore.getState().drawerOpen).toBe(false);

      // 4. Add second file, validate, open drawer, then remove-one-of-many
      act(() => {
        useProjectImportStore.getState().addFiles([
          createQueuedCadFile({ name: 'Annex-.dwg', path: 'C:/cad/Annex-.dwg', sizeBytes: 1200 })!,
        ]);
      });
      await waitFor(() => expect(screen.getByText('Annex-.dwg')).toBeInTheDocument());
      fireEvent.click(screen.getByRole('button', { name: /^Validate$/i }));
      expect(await screen.findByRole('button', { name: /1 Exceptions/i })).toBeInTheDocument();
      await waitFor(() => expect(screen.getByTestId('viewport-probe')).toHaveTextContent('cad-w1'));

      fireEvent.click(screen.getByRole('button', { name: /1 Exceptions/i }));
      expect(usePreflightStore.getState().drawerOpen).toBe(true);

      fireEvent.click(screen.getByRole('button', { name: 'Remove Annex-.dwg', hidden: true }));
      await waitFor(() => {
        expect(screen.queryByText('Annex-.dwg')).not.toBeInTheDocument();
      });
      expect(screen.getByText('Drawing-.dwg')).toBeInTheDocument();
      expect(usePreflightStore.getState().drawerOpen).toBe(false);
      expect(screen.getByTestId('viewport-probe')).toHaveTextContent('empty');
      expect(await screen.findByText('Pending check')).toBeInTheDocument();
      expect(useProjectImportStore.getState().selectedProfileId).toBe('ksa-commercial-metric');
      expect(usePreflightStore.getState().tier2Settings.gapHealingToleranceMm).toBe(30);
    } finally {
      window.external.sendMessage = previousSendMessage;
    }
  });
});
