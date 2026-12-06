import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type {
  LocalBuildApprovalRequest,
  LocalBuildApprovalResult,
  LocalBuildCancelResult,
  LocalBuildJobRequest,
  LocalBuildReview,
  LocalBuildReviewRequest,
  LocalBuildStartRequest,
  LocalBuildStartResult,
  LocalBuildStatusResult,
  LocalPartialExportConsentRequest,
  McpReopenQaResponse,
} from '@/shared/contracts/generated';

export const reviewLocalBuild = (request: LocalBuildReviewRequest) =>
  photinoBridge.invoke<LocalBuildReview>('conversion.build.review', request);

export const approveLocalBuild = (request: LocalBuildApprovalRequest) =>
  photinoBridge.invoke<LocalBuildApprovalResult>('conversion.build.approve', request);

export const consentToPartialExport = (request: LocalPartialExportConsentRequest) =>
  photinoBridge.invoke<LocalBuildApprovalResult>('conversion.build.partialExportConsent', request);

export const startApprovedLocalBuild = (request: LocalBuildStartRequest) =>
  photinoBridge.invoke<LocalBuildStartResult>('conversion.build.startApproved', request);

export const getLocalBuildStatus = (request: LocalBuildJobRequest) =>
  photinoBridge.invoke<LocalBuildStatusResult>('conversion.build.status', request);

export const cancelLocalBuild = (request: LocalBuildJobRequest) =>
  photinoBridge.invoke<LocalBuildCancelResult>('conversion.build.cancel', request);

export const reopenLocalBuildForQa = (request: LocalBuildJobRequest) =>
  photinoBridge.invoke<McpReopenQaResponse>('conversion.qa.reopen', request);
