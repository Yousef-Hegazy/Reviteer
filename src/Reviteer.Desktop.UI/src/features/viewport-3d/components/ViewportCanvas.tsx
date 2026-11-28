import { useEffect, useMemo, useState } from 'react';
import { Canvas } from '@react-three/fiber';
import { OrbitControls, OrthographicCamera, PerspectiveCamera } from '@react-three/drei';
import * as THREE from 'three';
import { useShellStore } from '../../../shared/stores/useShellStore';
import type { GridWorkerResponse } from '../workers/gridGeometryWorker';

function WorkerGrid() {
  const [positions, setPositions] = useState<Float32Array | null>(null);

  useEffect(() => {
    const worker = new Worker(
      new URL('../workers/gridGeometryWorker.ts', import.meta.url),
      { type: 'module' },
    );

    worker.onmessage = (event: MessageEvent<GridWorkerResponse>) => {
      setPositions(event.data.positions);
    };

    worker.postMessage({ size: 20, divisions: 20 });

    return () => {
      worker.terminate();
    };
  }, []);

  const geometry = useMemo(() => {
    const geom = new THREE.BufferGeometry();
    if (positions) {
      geom.setAttribute('position', new THREE.BufferAttribute(positions, 3));
    }
    return geom;
  }, [positions]);

  if (!positions) {
    return null;
  }

  return (
    <lineSegments geometry={geometry}>
      <lineBasicMaterial color="#64748b" />
    </lineSegments>
  );
}

export function ViewportCanvas() {
  const cameraMode = useShellStore((s) => s.cameraMode);

  return (
    <div className="relative h-full w-full flex-1 bg-surface">
      <Canvas frameloop="demand" dpr={[1, 2]}>
        {cameraMode === '3d' ? (
          <PerspectiveCamera makeDefault position={[10, 10, 10]} fov={45} />
        ) : (
          <OrthographicCamera makeDefault position={[0, 20, 0]} zoom={25} />
        )}
        <ambientLight intensity={0.75} />
        <WorkerGrid />
        <OrbitControls makeDefault enableRotate={cameraMode === '3d'} />
      </Canvas>
    </div>
  );
}
