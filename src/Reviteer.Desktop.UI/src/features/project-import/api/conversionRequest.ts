import type { ConversionStartRequest, FirmProfileOption, QueuedCadFile } from '@/features/project-import/types';
import type { CadFileCoordinationOverride } from '@/shared/contracts/generated';

export function buildCoordinationOverrides(
  files: readonly QueuedCadFile[],
): readonly CadFileCoordinationOverride[] | undefined {
  const overrides: CadFileCoordinationOverride[] = [];
  for (const file of files) {
    const patch = file.coordinationOverride;
    const hasCustomRole = Boolean(file.cadRole && file.cadRole !== (file.role === 'xref' ? 'Xref' : undefined));
    if (!patch && !hasCustomRole) continue;
    overrides.push({
      path: file.path,
      role: patch?.role ?? file.cadRole ?? null,
      levelName: patch?.levelName ?? null,
      elevationMm: patch?.elevationMm ?? null,
      explicitMillimetersPerUnit: patch?.explicitMillimetersPerUnit ?? null,
      translationXMm: patch?.translationXMm ?? null,
      translationYMm: patch?.translationYMm ?? null,
      rotationDeg: patch?.rotationDeg ?? null,
      knownDistanceCheck: patch?.knownDistanceCheck ?? null,
      confirmContradictoryUnits: Boolean(patch?.confirmContradictoryUnits),
      regions: patch?.regions ?? null,
    });
  }
  return overrides.length > 0 ? overrides : undefined;
}

export function buildConversionRequest(
  files: readonly QueuedCadFile[],
  profiles: readonly FirmProfileOption[],
  selectedProfileId: string,
  outputPath: string,
  arabicCadNormalization = true,
  requireCoordinateAlignment = false,
): ConversionStartRequest | null {
  if (files.length === 0) {
    return null;
  }
  const profile = profiles.find((p) => p.id === selectedProfileId) ?? profiles[0];
  if (!profile) {
    return null;
  }
  const coordinationOverrides = buildCoordinationOverrides(files);
  return {
    cadPaths: files.map((file) => file.path),
    profilePath: profile.path,
    templatePath: profile.templatePath,
    outputPath,
    arabicCadNormalization,
    ...(coordinationOverrides ? { coordinationOverrides } : {}),
    ...(requireCoordinateAlignment ? { requireCoordinateAlignment } : {}),
  };
}

export function getConversionInputKey(request: ConversionStartRequest | null): string | null {
  if (!request) {
    return null;
  }
  return JSON.stringify({
    cadPaths: request.cadPaths,
    profilePath: request.profilePath,
    templatePath: request.templatePath,
    // outputPath is a build parameter, not a conversion input: changing it must not invalidate answers.
    arabicCadNormalization: request.arabicCadNormalization ?? true,
    ...(request.coordinationOverrides ? { coordinationOverrides: request.coordinationOverrides } : {}),
    ...(request.requireCoordinateAlignment ? { requireCoordinateAlignment: true } : {}),
  });
}
