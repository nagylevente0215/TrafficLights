// V421.10: Separater Synchronizer für Position-Updates ohne Re-Render der Panels

import { useEffect } from 'react';
import { bindValue, useValue } from 'cs2/api';
import { updateAllPositions } from './positionRegistry';

export default function PositionSynchronizer() {
  const screenPointMap = useValue<ScreenPointMap>(bindValue("C2VM.TLE", "GetScreenPoint", {}));

  useEffect(() => {
    updateAllPositions(screenPointMap);
  }, [screenPointMap]);

  // Rendert nichts - nur für Side-Effects
  return null;
}
