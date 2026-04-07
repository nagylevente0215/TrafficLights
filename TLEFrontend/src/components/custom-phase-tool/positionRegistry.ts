// V421.10: Position-Registry für direkte DOM-Updates ohne React Re-Render
// V421.11: Zoom-basierte Skalierung hinzugefügt
// V421.13: Sofortige Position bei Registrierung (Timing-Fix)

type PanelRef = HTMLElement;

const registry = new Map<string, PanelRef>();

// V421.13: Speichere aktuelles screenPointMap für späte Registrierungen
let currentScreenPointMap: ScreenPointMap = {};

// V421.13: Einzelnes Element positionieren (wiederverwendbar)
function applyPosition(element: PanelRef, pos: ScreenPoint): void {
  // @ts-expect-error: cohtml specific extension
  element.style.leftPX = pos.left;
  // @ts-expect-error: cohtml specific extension
  element.style.topPX = pos.top;
  // V421.11: Zoom-Scale als CSS Variable
  const s = pos.scale ?? 1.0;
  element.style.setProperty('--panel-scale', s.toFixed(2));
}

export function registerPanel(key: string, element: PanelRef): void {
  registry.set(key, element);
  // V421.13: Sofort Position setzen wenn verfügbar (Timing-Fix)
  const pos = currentScreenPointMap[key];
  if (pos) {
    applyPosition(element, pos);
  }
}

export function unregisterPanel(key: string): void {
  registry.delete(key);
}

export function updateAllPositions(screenPointMap: ScreenPointMap): void {
  // V421.13: Speichere für späte Registrierungen
  currentScreenPointMap = screenPointMap;

  registry.forEach((element, key) => {
    const pos = screenPointMap[key];
    if (pos && element) {
      applyPosition(element, pos);
    }
  });
}
