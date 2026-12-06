export interface ImportActionGateState {
  hasFiles: boolean;
  hasProfile: boolean;
  isBusy: boolean;
  isMutationPending: boolean;
  isScopeBlocked: boolean;
  isCoordinationBlocked: boolean;
}

export type ImportActionDisabledReason =
  | 'noDrawing'
  | 'noProfile'
  | 'busy'
  | 'scope'
  | 'coordination';

/**
 * Returns the first gate that blocks the Validate / Convert actions, or null when both are enabled.
 * Order follows the user's path: add a drawing, pick a profile, wait for jobs, then resolve decisions.
 */
export function getImportActionDisabledReason(
  state: ImportActionGateState,
): ImportActionDisabledReason | null {
  if (!state.hasFiles) return 'noDrawing';
  if (!state.hasProfile) return 'noProfile';
  if (state.isBusy || state.isMutationPending) return 'busy';
  if (state.isScopeBlocked) return 'scope';
  if (state.isCoordinationBlocked) return 'coordination';
  return null;
}
