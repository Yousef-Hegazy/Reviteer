import type { CadCoordinationDecision, InspectCadCoordinationRequest } from '@/shared/contracts/generated';

export function buildBrowserCoordinationFallback(
  request: InspectCadCoordinationRequest,
): CadCoordinationDecision {
  const overrideMap = new Map(
    (request.overrides ?? []).map((o) => [o.path.toLowerCase(), o]),
  );
  const files = request.cadPaths.map((path, index) => {
    const fileName = path.split(/[\\/]/).pop() ?? path;
    const ov = overrideMap.get(path.toLowerCase());
    const role = ov?.role ?? (/xref/i.test(fileName) ? 'Xref' : index === 0 ? 'PrimaryPlan' : 'FloorPlan');
    const scale = ov?.explicitMillimetersPerUnit ?? 1;
    return {
      fileId: `f${index}`,
      fileName,
      path,
      role,
      detectedInsUnits: 4,
      detectedUnitLabel: ov?.explicitMillimetersPerUnit ? 'override' : 'mm',
      unitStatus: ov?.knownDistanceCheck?.passed
        ? ('KnownDistanceVerified' as const)
        : ov?.explicitMillimetersPerUnit
          ? ('ExplicitOverride' as const)
          : ('Verified' as const),
      suggestedMillimetersPerUnit: null,
      effectiveMillimetersPerUnit: scale,
      unitEvidence: ov?.explicitMillimetersPerUnit ? `explicit scale (${scale} mm/unit)` : '$INSUNITS (mm)',
      sampleWidthsInDrawingUnits: [],
      extentMinDrawingUnits: null,
      extentMaxDrawingUnits: null,
      alignmentStatus: 'Resolved' as const,
      alignmentMethod: ov?.translationXMm || ov?.translationYMm || ov?.rotationDeg ? 'ExplicitTransform' : 'Identity',
      transform: {
        millimetersPerUnit: scale,
        sourceOriginMm: { x: 0, y: 0, z: 0 },
        targetOffsetMm: { x: ov?.translationXMm ?? 0, y: ov?.translationYMm ?? 0, z: ov?.elevationMm ?? 0 },
        rotationDeg: ov?.rotationDeg ?? 0,
        isRebased: false,
        sourceInsUnits: 4,
        unitEvidence: '$INSUNITS (mm)',
      },
      knownDistanceCheck: ov?.knownDistanceCheck ?? null,
      xrefCount: 0,
      resolvedXrefCount: 0,
      blockingReasons: [],
      levelName: ov?.levelName ?? null,
      elevationMm: ov?.elevationMm ?? 0,
    };
  });
  return {
    canBuild: true,
    requiresCoordinateAlignment: Boolean(request.requireCoordinateAlignment) || files.length > 1,
    sharedOriginMm: { x: 0, y: 0, z: 0 },
    trueNorthAngleDeg: -(overrideMap.get(request.cadPaths[0]?.toLowerCase() ?? '')?.rotationDeg ?? 0),
    alignmentStatus: 'Resolved',
    blockingReasons: [],
    files,
    xrefDiagnostics: [],
  };
}

