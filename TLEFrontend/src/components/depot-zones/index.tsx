/**
 * DepotZonesPanel.tsx - V400.105
 *
 * V400.105: Dynamische Transport-Icons
 *   - Neuer State: selectedLineType
 *   - useEffect: Ruft tle.getLineTransportType ab
 *   - Icon: getTransportIcon(selectedLineType) statt hardcoded 'bus'
 *
 * V400.104: Flexbox-Zentrierung + Inline Label
 *   - Checkbox: position:absolute → display:flex + justifyContent/alignItems:center
 *   - zoneName: display:flex + flexDirection:row + justifyContent:flex-start
 *   - assignCurrentLabel: marginLeft 4rem → 2rem (weniger Abstand in Flex-Row)
 *
 * V400.103: Reihenfolge + Checkbox + Label-Fix
 *   - Reihenfolge: Linie → Slider → Keine Zone (statt Slider → Linie)
 *   - Radio Buttons → Checkbox (Quadrate statt Kreise, Cohtml-kompatibler)
 *   - "(aktuell)" Label Padding reduziert (6rem → 4rem)
 *
 * V400.102: Radio-Zentrierung Fix + Toggle verschieben
 *   - Radio Button Offset korrigiert: 5rem → 3rem (Cohtml box-sizing: border-box!)
 *   - Feature Toggle aus Zonen-Tab entfernt
 *   - Feature Toggle in Zuweisen-Tab eingefügt (IMMER sichtbar, nicht nur bei Linie!)
 *
 * V400.101: Zuweisen-Tab Feinschliff
 *   - Radio Button Zentrierung (position: absolute statt flexbox)
 *   - Detail-Schrift prägnanter (opacity 0.65 statt 0.5)
 *   - Fahrzeuganzahl in Zonen-Details (maxVehicles)
 *   - "Keine Zone" oben mit Divider abgetrennt
 *
 * V400.100a: Quick Fix
 *   - Inline Style für "(aktuell)" Label extrahiert
 *
 * V400.100: Zuweisen-Tab UI Redesign
 *   - Linien-Header: Card-Design mit Transport-Icon
 *   - Zone Options: Card-Style mit farbigem Punkt, mehr Infos
 *   - Transport Icons: Bus, Tram, Metro, Train, Ferry, Airplane
 *   - Modernisierte Styles: Submit Button, Empty State, Info Hint
 *
 * V400.99: UI Improvements
 *   - Icon Container: Dezenter eckiger Rahmen für Header-Icons
 *
 * V400.98c: Finaler UI Polish
 *   - Button-Alignment: +/- und ... auf gleicher Höhe (lineHeight: 1)
 *
 * V400.98b: UI Polish
 *   - X-Achse: 12 Labels (-48 bis 0) unter jedem Balken
 *
 * V400.98: UI Redesign
 *   - Activity Chart: 48h (12x4h) mit Grid und Achsen
 *   - Feature Toggle: Modernes Card-Design mit Status-Badge
 *
 * Eigenstaendiges Sub-Panel fuer Depot Zones Feature.
 * Wird neben der Verkehrsleitzentrale angezeigt.
 *
 * V400.88: UI Rehaul
 * V400.86: Cleanup & Polish
 * V400.85: Zone Edit Feature (Inline Expansion)
 *
 * CS2-UI Regeln: kein calc(), nur rem, keine Emojis, kein gap
 */
import { useContext, useCallback, useState, useMemo, useEffect, useRef, CSSProperties } from 'react';
import styled from 'styled-components';
import { LocaleContext } from '@/context';
import { getString } from '@/localisations';
import { bindValue, useValue, trigger, call } from 'cs2/api';

// =============================================================================
// TYPES (V400.43: extracted interface)
// =============================================================================

interface DepotZone {
  id: number;
  name: string;
  color: string;
  active: boolean;
  depotCount?: number;       // V400.89: Number of depots within the zone
  lineCount?: number;        // V400.97: Number of assigned lines
  activeVehicles?: number;   // V400.97: Fahrzeuge der Zonen-Depots, die nicht geparkt sind (Depot-Sicht, NICHT "Fahrzeuge der Zonen-Linien")
  maxVehicles?: number;      // V400.97: Placeholder for future use
  // V459.1.4 (DZA-4): Aufschluesselung von activeVehicles (Summe == activeVehicles, per Konstruktion im Backend)
  onLineVehicles?: number;     // faehrt auf einer Linie, die dieser Zone zugewiesen ist
  returningVehicles?: number;  // Rueckkehr / Linie aufgegeben / Wartung
  otherVehicles?: number;      // Fremdlinie, keine Route, Re-Tasking, fremder Depot-Typ im Polygon
  activityHistory?: number[];  // V401.46: 12-bucket activity history (4h per bucket, 48h total)
  allowUnrestrictedLines?: boolean;  // V401.43: Allow unrestricted lines to use zone depots
}

// V401.57: Extended with display data (history + live)
interface PreparedZone extends DepotZone {
  activityData: number[];      // 12 history values
  displayData: number[];       // 13 values: history + live
  liveValue: number;           // Current active vehicles
}

interface DrawingState {
  isDrawing: boolean;
  // V412.3: isPending entfernt (war immer false seit V402.6)
  pointCount: number;
  maxPoints: number;
  minPoints: number;
  creationFailed?: boolean;  // V401.45: Zone creation failed (overlap)
  isEditing?: boolean;       // V403: Zone vertex editing active
  editingZoneId?: number;    // V403: Which zone is being edited
}

// =============================================================================
// BINDINGS (outside component — module level)
// =============================================================================

// Binding: Verfuegbare Depot-Zonen (live vom Backend)
const availableDepotZones$ = bindValue<string>('C2VM.TLE', 'tle.availableDepotZones', '[]');

// Binding: Global depot zones feature toggle
const depotZonesEnabled$ = bindValue<boolean>('C2VM.TLE', 'tle.depotZonesEnabled', false);

// V400.43: Drawing state binding (polled by frontend)
const depotZoneDrawingState$ = bindValue<string>('C2VM.TLE', 'tle.depotZoneDrawingState',
  '{"isDrawing":false,"pointCount":0,"maxPoints":20,"minPoints":3,"creationFailed":false,"isEditing":false,"editingZoneId":-1}');

// =============================================================================
// COLORS
// =============================================================================
const TEAL = 'rgba(0, 180, 180, 1)';
const TEAL_LIGHT = 'rgba(50, 210, 210, 1)';
const TEAL_BG = 'rgba(0, 180, 180, 0.15)';
const BORDER = 'rgba(255, 255, 255, 0.08)';
const TEXT_PRIMARY = 'rgba(255, 255, 255, 0.9)';
const TEXT_SECONDARY = 'rgba(255, 255, 255, 0.5)';
const TEXT_DIM = 'rgba(255, 255, 255, 0.35)';
const BG_DARK = 'rgba(0, 0, 0, 0.2)';
const HOVER_BG = 'rgba(255, 255, 255, 0.03)';
const CLOSE_HOVER = 'rgba(239, 68, 68, 0.25)';
const DRAWING_BG = 'rgba(0, 180, 180, 0.08)';

// V400.85: Zone color palette (must match DepotZoneData.PRESET_COLORS order!)
// V400.86: nameKey statt hardcoded name — lokalisiert via t(nameKey)
const ZONE_PRESET_COLORS = [
  { index: 0, hex: '#3B82F6', nameKey: 'DEPOT_ZONES_ColorBlue' },      // COLOR_BLUE
  { index: 1, hex: '#22C55E', nameKey: 'DEPOT_ZONES_ColorGreen' },     // COLOR_GREEN
  { index: 2, hex: '#F97316', nameKey: 'DEPOT_ZONES_ColorOrange' },    // COLOR_ORANGE
  { index: 3, hex: '#A855F7', nameKey: 'DEPOT_ZONES_ColorPurple' },    // COLOR_PURPLE
  { index: 4, hex: '#EF4444', nameKey: 'DEPOT_ZONES_ColorRed' },       // COLOR_RED
  { index: 5, hex: '#14B8A6', nameKey: 'DEPOT_ZONES_ColorTeal' },      // COLOR_TEAL
  { index: 6, hex: '#EC4899', nameKey: 'DEPOT_ZONES_ColorPink' },      // COLOR_PINK
  { index: 7, hex: '#F59E0B', nameKey: 'DEPOT_ZONES_ColorAmber' },     // COLOR_AMBER
];

// V400.85: Helper — Convert zone.color hex string to color index
// WICHTIG: Backend sendet "#RRGGBB" Format (ohne Alpha)
const getColorIndexFromHex = (hexColor: string): number => {
  // Normalize: uppercase, remove #
  const normalized = hexColor.toUpperCase().replace('#', '').substring(0, 6);
  const index = ZONE_PRESET_COLORS.findIndex(c =>
    c.hex.toUpperCase().replace('#', '') === normalized
  );
  return index >= 0 ? index : 0;  // Fallback zu Blau (Index 0)
};

// =============================================================================
// STYLE MERGE HELPER
// =============================================================================

/** Merge base style with overrides — eliminates duplicated hover/active variants */
const m = (...styles: CSSProperties[]): CSSProperties =>
  Object.assign({}, ...styles);

// =============================================================================
// V413.19: STYLED COMPONENTS (CSS :hover statt JS hover state)
// =============================================================================

const CloseButton = styled.div`
  width: 28rem;
  height: 28rem;
  display: flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  color: ${TEXT_SECONDARY};
  background: transparent;
  border: 1rem solid ${BORDER};
  border-radius: 0;
  transition: background 0.15s, color 0.15s, border-color 0.15s;
  &:hover {
    color: white;
    background: ${CLOSE_HOVER};
    border: 1rem solid rgba(239, 68, 68, 0.4);
  }
`;

const TabButton = styled.div<{ $active: boolean }>`
  flex: 1 1 0%;
  min-width: 0;
  padding: 10rem 8rem;
  text-align: center;
  font-size: 11rem;
  font-weight: 600;
  cursor: pointer;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  text-transform: uppercase;
  letter-spacing: 0.3rem;
  color: ${(p: { $active: boolean }) => p.$active ? TEAL_LIGHT : TEXT_SECONDARY};
  background: ${(p: { $active: boolean }) => p.$active ? 'rgba(0, 0, 0, 0.15)' : 'transparent'};
  border-bottom: ${(p: { $active: boolean }) => p.$active ? `2rem solid ${TEAL}` : '2rem solid transparent'};
  transition: color 0.15s, background 0.15s;
  &:hover {
    color: ${(p: { $active: boolean }) => p.$active ? TEAL_LIGHT : TEXT_PRIMARY};
    background: ${(p: { $active: boolean }) => p.$active ? 'rgba(0, 0, 0, 0.15)' : HOVER_BG};
  }
`;

const CancelDrawingButton = styled.div`
  padding: 4rem 10rem;
  background: rgba(239, 68, 68, 0.15);
  border: 1rem solid rgba(239, 68, 68, 0.3);
  border-radius: 0;
  font-size: 10rem;
  font-weight: 600;
  color: rgba(239, 68, 68, 0.9);
  cursor: pointer;
  text-transform: uppercase;
  letter-spacing: 0.3rem;
  transition: background 0.15s;
  &:hover {
    background: rgba(239, 68, 68, 0.25);
  }
`;

const AddZoneButton = styled.div`
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 10rem 16rem;
  background: ${TEAL};
  border-radius: 0;
  font-size: 11rem;
  font-weight: 700;
  color: white;
  cursor: pointer;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  border: none;
  margin-bottom: 16rem;
  transition: background 0.15s;
  &:hover {
    background: rgba(0, 200, 200, 1);
  }
`;

const ZoneCard = styled.div<{ $inactive?: boolean; $expanded?: boolean }>`
  background: rgba(0, 0, 0, 0.12);
  border-radius: 0;
  margin-bottom: 6rem;
  overflow: hidden;
  opacity: ${(p: { $inactive?: boolean }) => p.$inactive ? 0.5 : 1};
  transition: background 0.15s;
  &:hover {
    background: ${(p: { $expanded?: boolean }) => p.$expanded ? 'rgba(0, 0, 0, 0.12)' : 'rgba(255, 255, 255, 0.06)'};
  }
`;

const ZoneCardHeader = styled.div`
  display: flex;
  align-items: center;
  padding: 10rem 12rem;
  cursor: pointer;
`;

// V443.20: cursor/hover/transition ENTFERNT — der Dot ist reine Farbanzeige, kein Button.
// Der onClick am Render war seit V401.56 leer (Color-Picker kam nie) und stoppte per
// stopPropagation sogar die Karten-Expansion: Klick-Affordanz ohne Funktion ist
// irrefuehrend (C5-Checkup "tote onClick-Handler"). Klicks fallen jetzt zum
// ZoneCardHeader durch (Expansion); Farbe aendern laeuft weiter ueber das Edit-Panel.
const ColorDot = styled.div<{ $color: string }>`
  width: 10rem;
  height: 10rem;
  border-radius: 0;
  flex-shrink: 0;
  margin-right: 10rem;
  background: ${(p: { $color: string }) => p.$color};
`;

const ExpandButton = styled.div`
  width: 24rem;
  height: 24rem;
  display: flex;
  align-items: center;
  justify-content: center;
  border-radius: 0;
  background: transparent;
  color: ${TEXT_SECONDARY};
  font-size: 16rem;
  font-weight: 600;
  line-height: 1;
  cursor: pointer;
  border: none;
  transition: background 0.15s, color 0.15s;
  &:hover {
    background: rgba(255, 255, 255, 0.1);
    color: ${TEXT_PRIMARY};
  }
`;

const ShapeEditButton = styled.div<{ $active?: boolean }>`
  display: flex;
  align-items: center;
  justify-content: center;
  width: 24rem;
  height: 24rem;
  border-radius: 0;
  background: ${(p: { $active?: boolean }) => p.$active ? 'rgba(239, 68, 68, 0.15)' : 'transparent'};
  cursor: pointer;
  transition: background 0.15s;
  &:hover {
    background: ${(p: { $active?: boolean }) => p.$active ? 'rgba(239, 68, 68, 0.25)' : 'rgba(255, 255, 255, 0.1)'};
  }
`;

const MenuButton = styled.div`
  width: 24rem;
  height: 24rem;
  display: flex;
  align-items: center;
  justify-content: center;
  border-radius: 0;
  background: transparent;
  cursor: pointer;
  margin-left: 4rem;
  border: none;
  transition: background 0.15s;
  &:hover {
    background: rgba(255, 255, 255, 0.1);
  }
`;

const ZoneActionButton = styled.div<{ $last?: boolean }>`
  flex: 1 1 0%;
  padding: 7rem 10rem;
  background: rgba(255, 255, 255, 0.06);
  border: 1rem solid ${BORDER};
  border-radius: 0;
  color: ${TEXT_SECONDARY};
  font-size: 10rem;
  font-weight: 600;
  cursor: pointer;
  text-align: center;
  margin-right: ${(p: { $last?: boolean }) => p.$last ? '0rem' : '6rem'};
  text-transform: uppercase;
  letter-spacing: 0.3rem;
  transition: background 0.15s, color 0.15s, border-color 0.15s;
  &:hover {
    background: rgba(255, 255, 255, 0.12);
    color: ${TEXT_PRIMARY};
    border: 1rem solid rgba(255, 255, 255, 0.2);
  }
`;

const ConfirmDeleteButton = styled.div`
  flex: 1 1 0%;
  padding: 7rem 10rem;
  background: rgba(239, 68, 68, 0.3);
  border: 1rem solid rgba(239, 68, 68, 0.5);
  border-radius: 0;
  color: #ff6b6b;
  font-size: 10rem;
  font-weight: 600;
  cursor: pointer;
  text-align: center;
  margin-right: 6rem;
  text-transform: uppercase;
  letter-spacing: 0.3rem;
  transition: background 0.15s;
  &:hover {
    background: rgba(239, 68, 68, 0.5);
  }
`;

const CancelDeleteButton = styled.div`
  flex: 1 1 0%;
  padding: 7rem 10rem;
  background: rgba(100, 100, 100, 0.2);
  border: 1rem solid ${BORDER};
  border-radius: 0;
  color: ${TEXT_SECONDARY};
  font-size: 10rem;
  font-weight: 600;
  cursor: pointer;
  text-align: center;
  text-transform: uppercase;
  letter-spacing: 0.3rem;
  transition: background 0.15s;
  &:hover {
    background: rgba(100, 100, 100, 0.4);
  }
`;

const SaveButton = styled.div`
  flex: 1 1 0%;
  padding: 10rem 16rem;
  background: ${TEAL};
  border: none;
  border-radius: 0;
  color: white;
  font-size: 11rem;
  font-weight: 600;
  cursor: pointer;
  margin-right: 8rem;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  text-align: center;
  transition: background 0.15s;
  &:hover {
    background: ${TEAL_LIGHT};
  }
`;

const CancelEditButton = styled.div`
  flex: 1 1 0%;
  padding: 10rem 16rem;
  background: rgba(255, 255, 255, 0.08);
  border: 1rem solid rgba(255, 255, 255, 0.12);
  border-radius: 0;
  color: ${TEXT_SECONDARY};
  font-size: 11rem;
  font-weight: 600;
  cursor: pointer;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  text-align: center;
  transition: background 0.15s;
  &:hover {
    background: rgba(255, 255, 255, 0.15);
  }
`;

const FeatureCard = styled.div<{ $active?: boolean }>`
  display: flex;
  flex-direction: column;
  padding: 14rem;
  background: ${(p: { $active?: boolean }) => p.$active ? 'rgba(50, 210, 210, 0.12)' : 'rgba(0, 0, 0, 0.2)'};
  border: 1rem solid ${(p: { $active?: boolean }) => p.$active ? 'rgba(50, 210, 210, 0.25)' : BORDER};
  border-radius: 0;
  margin-bottom: 16rem;
  cursor: pointer;
  transition: background 0.15s;
  &:hover {
    background: ${(p: { $active?: boolean }) => p.$active ? 'rgba(50, 210, 210, 0.18)' : 'rgba(255, 255, 255, 0.04)'};
  }
`;

const ZoneOption = styled.div<{ $selected?: boolean }>`
  display: flex;
  align-items: center;
  padding: 12rem;
  cursor: pointer;
  background: ${(p: { $selected?: boolean }) => p.$selected ? 'rgba(50, 210, 210, 0.15)' : 'rgba(0, 0, 0, 0.1)'};
  border-radius: 0;
  margin-bottom: 6rem;
  border: ${(p: { $selected?: boolean }) => p.$selected ? `1rem solid ${TEAL}` : '1rem solid transparent'};
  transition: background 0.15s;
  &:hover {
    background: ${(p: { $selected?: boolean }) => p.$selected ? 'rgba(50, 210, 210, 0.15)' : 'rgba(255, 255, 255, 0.08)'};
  }
`;

// V400.100: Konsistent mit Edit Panel Button (war Inline-Style S.assignSubmitBtn)
// V443.20: In styled-component gewandelt fuer &:hover nach SaveButton-Muster — der
// wichtigste CTA des Assign-Tabs war der einzige Button ohne Hover-Feedback.
// Zustands-Optik exakt wie der alte Inline-Merge (disabled: grau/0.4, busy: 0.6,
// disabled gewinnt vor busy); Hover hellt NUR im klickbaren Zustand auf —
// disabled/busy bekommen bewusst kein Feedback (C5: keine tote Affordanz).
// Zwei Boolean-Props = max 4 CSS-Klassen, kein C2-Stylesheet-Leak.
const AssignSubmitButton = styled.div<{ $disabled?: boolean; $busy?: boolean }>`
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 12rem 16rem;
  background: ${(p: { $disabled?: boolean }) => p.$disabled ? 'rgba(100, 100, 100, 0.3)' : TEAL};
  border-radius: 0;
  font-size: 11rem;
  font-weight: 600;
  color: white;
  cursor: ${(p: { $disabled?: boolean; $busy?: boolean }) => (p.$disabled || p.$busy) ? 'default' : 'pointer'};
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  border: none;
  margin-top: 16rem;
  opacity: ${(p: { $disabled?: boolean; $busy?: boolean }) => p.$disabled ? 0.4 : p.$busy ? 0.6 : 1};
  transition: background 0.15s;
  &:hover {
    background: ${(p: { $disabled?: boolean; $busy?: boolean }) => p.$disabled ? 'rgba(100, 100, 100, 0.3)' : p.$busy ? TEAL : TEAL_LIGHT};
  }
`;

// =============================================================================
// STYLES
// =============================================================================

const S: Record<string, CSSProperties> = {
  // --- PANEL SHELL ---
  panel: {
    width: '420rem',
    minWidth: '380rem',
    maxWidth: '480rem',
    maxHeight: '70vh',
    backgroundColor: 'var(--ttePanelBg)',
    backdropFilter: 'var(--ttePanelBlur)',
    borderRadius: '0',
    border: `1rem solid ${BORDER}`,
    color: TEXT_PRIMARY,
    fontSize: '12rem',
  },

  inner: {
    display: 'flex',
    flexDirection: 'column',
    flex: 1,
    overflow: 'hidden',
  },

  // --- HEADER ---
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: '12rem 16rem',
    borderBottom: `1rem solid ${BORDER}`,
    background: 'rgba(0, 0, 0, 0.15)',
  },

  // V400.88: headerTitle renamed to headerTitleText (icon moved outside)
  headerTitleText: {
    fontSize: '13rem',
    fontWeight: 700,
    color: TEAL_LIGHT,
    letterSpacing: '0.5rem',
    textTransform: 'uppercase',
  },

  headerLeft: {
    display: 'flex',
    alignItems: 'center',
    minWidth: 0,
    flex: '1 1 0%',
  },

  // V400.99: Icon Container - wiederverwendbares Design für alle Panels
  headerIconBox: {
    width: '32rem',
    height: '32rem',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    background: 'rgba(0, 0, 0, 0.25)',
    borderRadius: '0',
    marginRight: '10rem',
    flexShrink: 0,
  },

  headerTitleGroup: {
    display: 'flex',
    flexDirection: 'column',
    minWidth: 0,
    flex: '1 1 0%',
  },

  headerSubtitle: {
    fontSize: '11rem',
    fontWeight: 500,
    color: TEXT_PRIMARY,
    marginTop: '2rem',
    whiteSpace: 'nowrap',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    maxWidth: '100%',
  },

  // --- TAB BAR ---
  tabBar: {
    display: 'flex',
    borderBottom: `1rem solid ${BORDER}`,
    background: 'rgba(0, 0, 0, 0.1)',
  },

  // --- CONTENT ---
  content: {
    padding: '16rem',
    display: 'flex',
    flexDirection: 'column',
    flex: 1,
    overflowY: 'auto',
  },

  // --- TOGGLE ---
  toggleRow: {
    display: 'flex',
    alignItems: 'center',
    // gap funktioniert nicht in CS2 cohtml!
    padding: '12rem 0',
    borderBottom: `1rem solid ${BORDER}`,
    marginBottom: '16rem',
    cursor: 'pointer',
  },

  toggleTrack: {
    width: '32rem',
    height: '16rem',
    borderRadius: '0',
    background: 'rgba(255, 255, 255, 0.15)',
    position: 'relative',
    cursor: 'pointer',
    flexShrink: 0,
    marginRight: '12rem',
  },

  toggleKnob: {
    position: 'absolute',
    top: '2rem',
    left: '2rem',
    width: '12rem',
    height: '12rem',
    borderRadius: '0',
    background: 'white',
  },

  toggleTextWrap: {
    display: 'flex',
    flexDirection: 'column',
    // gap funktioniert nicht in CS2 cohtml!
    minWidth: 0,
  },

  toggleLabel: {
    fontSize: '11rem',
    fontWeight: 600,
    color: TEXT_SECONDARY,
    marginBottom: '2rem',
  },

  toggleHint: {
    fontSize: '9rem',
    color: TEXT_DIM,
    lineHeight: 1.4,
  },

  // =========================================================================
  // V400.98: Modern Feature Toggle Card
  // =========================================================================

  featureCardRow: {
    display: 'flex',
    alignItems: 'center',
  },

  // V401.70: Transition für smooth toggle animation hinzugefügt
  featureToggle: {
    width: '44rem',
    height: '24rem',
    borderRadius: '0',
    background: 'rgba(255, 255, 255, 0.12)',
    position: 'relative',
    flexShrink: 0,
    marginRight: '14rem',
    transition: 'background 0.2s',
  },

  featureToggleActive: {
    background: TEAL,
  },

  // V401.70: Transition für smooth knob slide hinzugefügt
  featureToggleKnob: {
    position: 'absolute',
    top: '3rem',
    left: '3rem',
    width: '18rem',
    height: '18rem',
    borderRadius: '0',
    background: 'rgba(255, 255, 255, 0.9)',
    transition: 'left 0.2s, background 0.2s',
  },

  featureToggleKnobActive: {
    left: '23rem',
    background: 'white',
  },

  featureInfo: {
    flex: '1 1 0%',
    minWidth: 0,
  },

  featureTitle: {
    fontSize: '12rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
    marginBottom: '3rem',
  },

  featureTitleActive: {
    color: TEAL_LIGHT,
  },

  featureDesc: {
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    lineHeight: 1.4,
  },

  featureStatus: {
    fontSize: '9rem',
    fontWeight: 600,
    textTransform: 'uppercase',
    letterSpacing: '0.5rem',
    padding: '4rem 8rem',
    borderRadius: '0',
    marginLeft: '12rem',
    flexShrink: 0,
  },

  featureStatusOn: {
    color: TEAL_LIGHT,
    background: 'rgba(50, 210, 210, 0.15)',
  },

  featureStatusOff: {
    color: TEXT_DIM,
    background: 'rgba(255, 255, 255, 0.05)',
  },

  // --- OVERVIEW: STATS ---
  statsRow: {
    display: 'flex',
    borderBottom: `1rem solid ${BORDER}`,
    paddingBottom: '12rem',
    marginBottom: '12rem',
  },

  statCell: {
    flex: '1 1 0%',
    minWidth: 0,
    textAlign: 'center',
    padding: '8rem 0',
  },

  statValue: {
    fontSize: '22rem',
    fontWeight: 700,
    color: TEAL_LIGHT,
    lineHeight: 1.1,
  },

  statLabel: {
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    textTransform: 'uppercase',
    marginTop: '4rem',
    letterSpacing: '0.5rem',
  },

  // --- OVERVIEW: INFO ---
  infoText: {
    fontSize: '11rem',
    color: TEXT_SECONDARY,
    lineHeight: 1.6,
    padding: '12rem',
    background: TEAL_BG,
    borderLeft: `2rem solid ${TEAL}`,
    borderRadius: '0',
    marginBottom: '16rem',
  },

  // --- OVERVIEW: QUICK STATS ---
  quickStatRow: {
    display: 'flex',
    justifyContent: 'space-between',
    alignItems: 'center',
    padding: '6rem 0',
  },

  quickStatLabel: {
    fontSize: '11rem',
    color: TEXT_SECONDARY,
  },

  quickStatValue: {
    fontSize: '12rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
  },

  // V401.60: Feature status value (active = teal, inactive = dim)
  quickStatValueActive: {
    fontSize: '12rem',
    fontWeight: 600,
    color: TEAL_LIGHT,
  },

  quickStatValueInactive: {
    fontSize: '12rem',
    fontWeight: 600,
    color: TEXT_DIM,
  },

  // --- DIVIDER ---
  divider: {
    height: '1rem',
    background: BORDER,
    margin: '0',
  },

  // V401.60: Icon wrapper inside add button (extracted from inline)
  addBtnIcon: {
    marginRight: '8rem',
    display: 'flex',
  },

  // --- ZONES: ZONE ROW ---
  zoneRow: {
    display: 'flex',
    flexDirection: 'column',
    padding: '0',
    borderBottom: `1rem solid ${BORDER}`,
  },

  zoneRowMain: {
    display: 'flex',
    alignItems: 'center',
    // gap funktioniert nicht in CS2 cohtml!
    padding: '12rem 0',
    cursor: 'pointer',
  },

  zoneColorBar: {
    width: '3rem',
    alignSelf: 'stretch',
    flexShrink: 0,
    marginRight: '10rem',
  },

  zoneBody: {
    flex: '1 1 0%',
    minWidth: 0,
    display: 'flex',
    flexDirection: 'column',
    // gap funktioniert nicht in CS2 cohtml!
    marginRight: '10rem',
  },

  // V400.104: zoneName mit Flex-Row damit "(aktuell)" inline bleibt
  // Cohtml Default ist flex-direction: column - wir brauchen row!
  // WICHTIG: justifyContent: 'flex-start' damit Items links bleiben!
  zoneName: {
    display: 'flex',
    flexDirection: 'row',
    justifyContent: 'flex-start',
    alignItems: 'center',
    flexWrap: 'wrap',
    fontSize: '12rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
    marginBottom: '2rem',
  },

  zoneDetail: {
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    display: 'flex',       // V400.90: Ensure inline layout
    flexWrap: 'wrap',      // V400.90: Allow wrapping on small panels
    alignItems: 'center',  // V400.90: Vertical alignment
  },

  zoneActions: {
    display: 'flex',
    // gap funktioniert nicht in CS2 cohtml!
    flexShrink: 0,
  },

  actionBtn: {
    display: 'flex',
    alignItems: 'center',
    // gap funktioniert nicht in CS2 cohtml!
    padding: '6rem 10rem',
    background: BG_DARK,
    borderRadius: '0',
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    cursor: 'pointer',
    border: `1rem solid ${BORDER}`,
    textTransform: 'uppercase',
    letterSpacing: '0.3rem',
    marginRight: '6rem',
  },

  // V400.46: Delete confirmation
  confirmRow: {
    display: 'flex',
    // gap funktioniert nicht in CS2 cohtml!
    flexShrink: 0,
  },

  confirmBtn: {
    padding: '4rem 8rem',
    background: 'rgba(239, 68, 68, 0.25)',
    border: '1rem solid rgba(239, 68, 68, 0.4)',
    borderRadius: '0',
    fontSize: '10rem',
    color: 'rgba(239, 68, 68, 1)',
    cursor: 'pointer',
    fontWeight: 600,
    marginRight: '4rem',
  },

  // V400.47: Cancel confirm button (neutral style)
  cancelConfirmBtn: {
    padding: '4rem 8rem',
    background: 'rgba(100, 100, 100, 0.2)',
    border: '1rem solid rgba(150, 150, 150, 0.4)',
    borderRadius: '0',
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    cursor: 'pointer',
    fontWeight: 500,
  },

  // --- ASSIGN TAB --- V400.88: Replaced assignHeader/assignLabel/assignLine
  assignLineHeader: {
    padding: '16rem 0 12rem 0',
  },

  assignLineLabel: {
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    textTransform: 'uppercase',
    letterSpacing: '0.5rem',
    marginBottom: '4rem',
  },

  assignLineName: {
    fontSize: '14rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
    lineHeight: 1.3,
  },

  // V400.100: Linien-Header als Card (ersetzt assignLineHeader Usage)
  assignLineCard: {
    display: 'flex',
    alignItems: 'center',
    background: 'rgba(0, 0, 0, 0.2)',
    borderRadius: '0',
    padding: '12rem',
    marginBottom: '16rem',
  },

  assignLineIconBox: {
    width: '36rem',
    height: '36rem',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    background: 'rgba(50, 210, 210, 0.15)',
    borderRadius: '0',
    marginRight: '12rem',
    flexShrink: 0,
  },

  assignLineInfo: {
    flex: '1 1 0%',
    minWidth: 0,
  },

  // V401.70: Checkbox Outer - position: relative für absolute Zentrierung des Inner
  checkboxOuter: {
    position: 'relative',
    width: '18rem',
    height: '18rem',
    borderRadius: '0',
    border: `2rem solid rgba(255, 255, 255, 0.3)`,
    flexShrink: 0,
    marginRight: '12rem',
  },

  // V401.71: Checkbox Inner - position: absolute mit korrigierten Offsets
  // WICHTIG: Border muss bei der Berechnung berücksichtigt werden!
  // parentSize: 18rem, borderWidth: 2rem, childSize: 8rem
  // contentArea = parentSize - (borderWidth x 2) = 18 - 4 = 14rem
  // offset = (contentArea - childSize) / 2 = (14 - 8) / 2 = 3rem
  checkboxInner: {
    position: 'absolute',
    top: '3rem',
    left: '3rem',
    width: '8rem',
    height: '8rem',
    borderRadius: '0',
    background: TEAL_LIGHT,
  },

  // V400.100: Farbiger Punkt vor Zonennamen in Assign Tab
  assignZoneColorDot: {
    width: '8rem',
    height: '8rem',
    borderRadius: '0',
    marginRight: '8rem',
    flexShrink: 0,
  },

  // V401.75: Container fuer Current Assignment Icon (ersetzt assignCurrentLabel)
  assignCurrentIcon: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    marginLeft: '6rem',
    width: '14rem',
    height: '14rem',
  },

  // V400.101: Prägnantere Detail-Schrift für Assign Tab (heller als TEXT_SECONDARY)
  assignZoneDetail: {
    fontSize: '10rem',
    color: 'rgba(255, 255, 255, 0.65)',
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
  },

  // V443.20: assignSubmitBtn (V400.100) zu styled-component AssignSubmitButton gewandelt
  // (Hover-Faehigkeit) — Definition s. oben bei den styled-components.

  // V400.100: Empty State als Card
  emptyState: {
    padding: '32rem 16rem',
    textAlign: 'center' as const,
    color: TEXT_SECONDARY,
    fontSize: '11rem',
    lineHeight: 1.6,
    background: 'rgba(0, 0, 0, 0.15)',
    borderRadius: '0',
  },

  // V400.100: Info Hint modernisiert
  infoHint: {
    padding: '12rem',
    fontSize: '10rem',
    color: TEAL_LIGHT,
    textAlign: 'center' as const,
    background: 'rgba(50, 210, 210, 0.08)',
    borderRadius: '0',
    marginBottom: '12rem',
    border: `1rem solid rgba(50, 210, 210, 0.2)`,
  },

  // V400.100: Konsistent mit editLabel
  sectionLabel: {
    fontSize: '9rem',
    color: TEXT_PRIMARY,
    opacity: 0.6,
    textTransform: 'uppercase',
    letterSpacing: '0.5rem',
    fontWeight: 600,
    marginBottom: '8rem',
  },

  // --- V400.43: DRAWING INDICATOR ---
  drawingIndicator: {
    display: 'flex',
    flexDirection: 'column',
    // gap funktioniert nicht in CS2 cohtml!
    padding: '12rem',
    background: DRAWING_BG,
    borderLeft: `3rem solid ${TEAL}`,
    borderRadius: '0',
    marginBottom: '16rem',
  },

  drawingHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    marginBottom: '8rem',
  },

  drawingTitle: {
    fontSize: '11rem',
    fontWeight: 700,
    color: TEAL_LIGHT,
    textTransform: 'uppercase',
    letterSpacing: '0.3rem',
  },

  drawingHint: {
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    lineHeight: 1.5,
    marginBottom: '8rem',
  },

  // V442.31-Fix (Zessons: "x / y Punkte" stand seit jeher in Einzelzeilen; mehrere Runden
  // vergeblich): Ursache = CS2/Cohtml-Default flex-direction:column — jeder JSX-Text-Node
  // ({a} / {b} {t}) wird ein eigenes Flex-Item. Fix: Container explizit Row + EIN Text-Node
  // (Template-String, s. Render-Stelle). white-space/inline greifen hier nicht.
  drawingProgress: {
    display: 'flex',
    flexDirection: 'row',
    flexWrap: 'wrap',
    alignItems: 'center',
    fontSize: '10rem',
    color: TEXT_DIM,
  },

  // V401.60: "kann geschlossen werden" highlight (extracted from inline)
  drawingCanCloseHint: {
    color: TEAL_LIGHT,
    marginLeft: '8rem',
  },

  // V412.3: pendingIndicator/pendingTitle/pendingDetail/pendingDots entfernt (Dead Code)

  // V400.99: Modernisiertes Edit Panel
  editPanel: {
    padding: '16rem',
    background: 'rgba(0, 0, 0, 0.3)',
    borderTop: `1rem solid ${BORDER}`,
    borderRadius: '0',
  },

  editSection: {
    marginBottom: '16rem',
  },

  // V400.99: Letzte Section ohne Margin
  editSectionLast: {
    marginBottom: 0,
  },

  editLabel: {
    fontSize: '9rem',
    color: TEXT_PRIMARY,
    opacity: 0.6,
    textTransform: 'uppercase',
    letterSpacing: '0.5rem',
    marginBottom: '8rem',
    fontWeight: 600,
  },

  editInput: {
    width: '100%',
    padding: '10rem 12rem',
    background: 'rgba(0, 0, 0, 0.3)',
    border: `1rem solid rgba(255, 255, 255, 0.15)`,
    borderRadius: '0',
    color: TEXT_PRIMARY,
    fontSize: '13rem',
    outline: 'none',
  },

  colorSwatchRow: {
    display: 'flex',
    flexWrap: 'wrap',
  },

  // V400.99: Größere Farbkreise, kompakteres Grid
  colorSwatch: {
    width: '32rem',
    height: '32rem',
    borderRadius: '0',
    cursor: 'pointer',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    marginRight: '6rem',
    marginBottom: '6rem',
    border: '2rem solid transparent',
  },

  colorSwatchSelected: {
    border: '2rem solid white',
    boxShadow: '0 0 0 1rem rgba(0, 0, 0, 0.5)',
  },

  // V400.85: Inner dot for selected color (statt Unicode Checkmark — sicherer in Cohtml)
  colorSwatchInner: {
    width: '10rem',
    height: '10rem',
    borderRadius: '0',
    background: 'white',
    boxShadow: '0 1rem 3rem rgba(0, 0, 0, 0.4)',
  },

  // V400.99: Buttons nebeneinander mit gleichem Flex
  editActions: {
    display: 'flex',
    marginTop: '16rem',
  },

  // =========================================================================
  // V400.97: Zone Card styles (zc* prefix)
  // =========================================================================

  zcInfo: {
    flex: '1 1 auto',
    minWidth: 0,
    overflow: 'hidden',
  },

  zcName: {
    fontSize: '12rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
    whiteSpace: 'nowrap',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
  },

  // V401.62: Stats Container mit Hintergrund
  zcStatsContainer: {
    display: 'flex',             // V401.64: flex (Cohtml kennt kein inline-flex!)
    flexDirection: 'row',        // V401.64: EXPLIZIT row (Cohtml Default ist column!)
    alignItems: 'center',
    alignSelf: 'flex-start',    // V401.64: Schrumpft auf Inhaltsgröße
    background: 'rgba(0, 0, 0, 0.25)',
    padding: '4rem 8rem',
    marginTop: '4rem',
  },

  // V401.62: Einzelner Stat mit fester Breite
  zcStatItem: {
    display: 'flex',
    alignItems: 'center',
    minWidth: '42rem',  // Platz fuer Icon (18) + Gap (4) + 2-stellige Zahl (~20)
  },

  // V401.62: Vertikaler Divider
  zcStatDivider: {
    width: '1rem',
    height: '14rem',
    background: 'rgba(255, 255, 255, 0.2)',
    marginLeft: '4rem',          // V401.63: Kompakter (war 8rem)
    marginRight: '4rem',         // V401.63: Kompakter (war 8rem)
  },

  // V401.62: Zahl neben Icon (in Stats-Container)
  zcStatNum: {
    fontSize: '12rem',
    color: 'rgba(255, 255, 255, 0.9)',
    marginLeft: '4rem',
    minWidth: '14rem',  // Platz fuer 2 Ziffern
    textAlign: 'right' as const,
  },

  zcHeaderActions: {
    display: 'flex',
    alignItems: 'center',
    flexShrink: 0,
    marginLeft: '8rem',
  },

  zcDetails: {
    padding: '0 12rem 12rem 12rem',
    borderTop: `1rem solid ${BORDER}`,
  },

  zcStatRow: {
    display: 'flex',
    marginTop: '10rem',
  },

  zcStatBox: {
    flex: '1 1 0%',
    background: 'rgba(0, 0, 0, 0.2)',
    borderRadius: '0',
    border: '1rem solid rgba(255, 255, 255, 0.08)',  // V401.55: Subtile Trennung
    padding: '8rem 4rem',   // V400.98c: Schmaler für 4 Boxen (war 8rem 10rem)
    marginRight: '4rem',    // V400.98c: Reduziert (war 6rem)
    textAlign: 'center' as const,
  },

  zcStatBoxLast: {
    marginRight: '0rem',
  },

  zcStatValue: {
    fontSize: '16rem',
    fontWeight: 700,
    color: TEXT_PRIMARY,
  },

  zcStatLabel: {
    fontSize: '9rem',
    color: TEXT_SECONDARY,
    marginTop: '2rem',
    textTransform: 'uppercase',
    letterSpacing: '0.3rem',
  },

  // V459.1.4 (DZA-4): Aufschluesselung der "Unterwegs"-Zahl unter den Stat-Boxen. EIN Text-Node (Template-String) —
  // mehrere Nodes waeren im Cohtml-Default (flex column) je eine Zeile (V442.31-Lehre).
  zcBreakdown: {
    marginTop: '6rem',
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    textAlign: 'center' as const,
  },

  // =========================================================================
  // V400.98: Activity Chart mit Grid (48h = 12 Balken × 4h)
  // =========================================================================

  zcChartWrap: {
    background: 'rgba(0, 0, 0, 0.2)',
    borderRadius: '0',
    padding: '12rem',
    marginTop: '10rem',
  },

  zcChartHeader: {
    display: 'flex',
    justifyContent: 'space-between',
    alignItems: 'center',
    marginBottom: '8rem',
  },

  zcChartTitle: {
    fontSize: '10rem',  // V401.55: Größer für bessere Lesbarkeit
    color: TEXT_PRIMARY,  // V401.55: Heller für klarere Hierarchie
    textTransform: 'uppercase',
    letterSpacing: '0.3rem',
    fontWeight: 600,
  },

  zcChartLegend: {
    fontSize: '8rem',
    color: TEXT_DIM,
  },

  // Chart Container mit Y-Achse
  zcChartContainer: {
    display: 'flex',
    alignItems: 'stretch',
  },

  // Y-Achse (links)
  zcChartYAxis: {
    display: 'flex',
    flexDirection: 'column',
    justifyContent: 'space-between',
    alignItems: 'flex-end',
    paddingRight: '6rem',
    width: '32rem',  // V401.55: Mehr Platz für 3-stellige Zahlen (z.B. 123)
    height: '48rem',
    flexShrink: 0,
  },

  zcChartYLabel: {
    fontSize: '8rem',
    color: TEXT_PRIMARY,
    fontWeight: 500,
    lineHeight: 1,
  },

  // Chart Area (Balken + Grid) - WICHTIG: position relative für Grid!
  zcChartArea: {
    flex: '1 1 0%',
    position: 'relative',
    height: '48rem',
  },

  // Grid Lines (horizontal) - als Border für bessere Kompatibilität
  zcChartGrid: {
    position: 'absolute',
    left: 0,
    right: 0,
    height: 0,
    borderTop: '1rem solid rgba(255, 255, 255, 0.08)',
  },

  // Balken Container - WICHTIG: position relative + zIndex für Layering
  zcChartBars: {
    display: 'flex',
    alignItems: 'flex-end',
    height: '48rem',
    position: 'relative',
    zIndex: 1,
  },

  zcChartBar: {
    flex: '1 1 0%',
    marginRight: '2rem',
    borderRadius: '0',
    minHeight: '2rem',
  },

  zcChartBarLast: {
    marginRight: '0rem',
  },

  // V401.57: Vertical separator between history and live
  zcChartSeparator: {
    width: '1rem',
    height: '48rem',
    background: 'rgba(255, 255, 255, 0.15)',
    marginRight: '4rem',
    marginLeft: '2rem',
    flexShrink: 0,
  },

  // V401.57: Live bar (current value) - full saturation
  zcChartBarLive: {
    flex: '1 1 0%',
    marginRight: '0rem',
    borderRadius: '0',
    minHeight: '2rem',
  },

  // V401.57b: X-axis separator space (matches bar separator width)
  zcChartXSeparatorSpace: {
    width: '7rem',
    flexShrink: 0,
  },

  // X-Achse (unten) - 12 Labels, aligned zu den Balken
  // WICHTIG: Muss exakt gleiche Flex-Struktur wie zcChartBar haben!
  zcChartXAxis: {
    display: 'flex',
    marginTop: '4rem',
    paddingLeft: '32rem',  // V401.55: Angepasst an neue Y-Achsen-Breite
  },

  // Jedes X-Label hat gleiche Flex-Struktur wie zcChartBar
  zcChartXLabel: {
    flex: '1 1 0%',
    marginRight: '2rem',
    fontSize: '7rem',
    color: TEXT_PRIMARY,
    textAlign: 'center',
    overflow: 'hidden',  // Schutz gegen Überlauf
  },

  // Letztes Label (0 = Jetzt) - kein marginRight, Teal-Farbe
  zcChartXLabelNow: {
    flex: '1 1 0%',
    marginRight: '0rem',
    fontSize: '7rem',
    color: TEAL,
    fontWeight: 600,
    textAlign: 'center',
    overflow: 'hidden',
  },

  zcActionRow: {
    display: 'flex',
    marginTop: '10rem',
  },

  // V401.43: Allow unrestricted lines toggle
  zcSettingsDivider: {
    height: '1rem',
    background: BORDER,
    margin: '12rem 0',
  } as CSSProperties,

  zcSettingsRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: '8rem 0',
  } as CSSProperties,

  zcSettingsLabel: {
    fontSize: '11rem',
    color: TEXT_SECONDARY,
    flex: 1,
  } as CSSProperties,

  zcSettingsToggle: {
    width: '36rem',
    height: '20rem',
    borderRadius: '0',
    background: 'rgba(255, 255, 255, 0.15)',
    position: 'relative',
    cursor: 'pointer',
    transition: 'background 0.2s',
    flexShrink: 0,
  } as CSSProperties,

  zcSettingsToggleActive: {
    background: TEAL,
  } as CSSProperties,

  zcSettingsToggleKnob: {
    width: '16rem',
    height: '16rem',
    borderRadius: '0',
    background: 'white',
    position: 'absolute',
    top: '2rem',
    left: '2rem',
    transition: 'left 0.2s',
  } as CSSProperties,

  zcSettingsToggleKnobActive: {
    left: '18rem',
  } as CSSProperties,

  // V401.45: Zone creation failed message
  zcCreationFailed: {
    padding: '8rem 12rem',
    marginBottom: '8rem',
    background: 'rgba(239, 68, 68, 0.15)',
    border: '1rem solid rgba(239, 68, 68, 0.4)',
    borderRadius: '0',
    color: '#ff8a8a',
    fontSize: '10rem',
    textAlign: 'center' as const,
  } as CSSProperties,

  zcDeleteConfirm: {
    display: 'flex',
    marginTop: '10rem',
  },

  // =========================================================================
  // V401.72: DASHBOARD STYLES (Overview Tab)
  // =========================================================================

  // V401.72: Dashboard Card — konsistentes Card-Design
  dashboardCard: {
    background: 'rgba(0, 0, 0, 0.2)',
    borderRadius: '0',
    padding: '12rem',
    marginBottom: '12rem',
  },

  dashboardCardLast: {
    marginBottom: '0rem',
  },

  // V401.72: Card Header mit Titel und optionalem Status Badge
  dashboardCardHeader: {
    display: 'flex',
    justifyContent: 'space-between',
    alignItems: 'center',
    marginBottom: '10rem',
  },

  dashboardCardTitle: {
    fontSize: '10rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
    textTransform: 'uppercase',
    letterSpacing: '0.5rem',
  },

  // V401.72: Status Badge (Aktiv/Inaktiv)
  statusBadge: {
    display: 'flex',
    alignItems: 'center',
    padding: '3rem 8rem',
    borderRadius: '0',
    fontSize: '9rem',
    fontWeight: 600,
    textTransform: 'uppercase',
    letterSpacing: '0.3rem',
  },

  statusBadgeActive: {
    background: 'rgba(50, 210, 210, 0.2)',
    color: TEAL_LIGHT,
  },

  statusBadgeInactive: {
    background: 'rgba(255, 255, 255, 0.1)',
    color: TEXT_SECONDARY,
  },

  // Status Dot (vor "AKTIV" Text)
  statusDot: {
    width: '6rem',
    height: '6rem',
    borderRadius: '0',
    marginRight: '5rem',
  },

  statusDotActive: {
    background: TEAL_LIGHT,
  },

  statusDotInactive: {
    background: TEXT_SECONDARY,
  },

  // V401.72: Stat Row (Label links, Value rechts)
  dashboardStatRow: {
    display: 'flex',
    justifyContent: 'space-between',
    alignItems: 'center',
    padding: '6rem 0',
    borderBottom: `1rem solid ${BORDER}`,
  },

  dashboardStatRowLast: {
    borderBottom: 'none',
  },

  dashboardStatLabel: {
    fontSize: '11rem',
    color: TEXT_SECONDARY,
  },

  dashboardStatValue: {
    fontSize: '11rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
  },

  // V401.72: Progress Bar Container
  progressBarWrap: {
    display: 'flex',
    alignItems: 'center',
    flex: '1 1 0%',
    marginLeft: '12rem',
  },

  progressBarTrack: {
    position: 'relative',
    flex: '1 1 0%',
    height: '8rem',
    background: 'rgba(255, 255, 255, 0.1)',
    borderRadius: '0',
    marginRight: '10rem',
  },

  progressBarFill: {
    position: 'absolute',
    top: '0rem',
    left: '0rem',
    height: '8rem',
    borderRadius: '0',
  },

  progressBarLabel: {
    fontSize: '11rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
    minWidth: '32rem',
    textAlign: 'right' as const,
  },

  // V401.72: Mini Sparkline für Overview (kompakter als Zone-Chart)
  miniSparklineWrap: {
    marginTop: '8rem',
  },

  miniSparklineBars: {
    display: 'flex',
    alignItems: 'flex-end',
    height: '32rem',
  },

  miniSparklineBar: {
    flex: '1 1 0%',
    marginRight: '2rem',
    borderRadius: '0',
    minHeight: '2rem',
    background: TEAL,
    opacity: 0.6,
  },

  miniSparklineBarLast: {
    marginRight: '0rem',
    opacity: 1,
  },

  miniSparklineXAxis: {
    display: 'flex',
    justifyContent: 'space-between',
    marginTop: '4rem',
  },

  miniSparklineXLabel: {
    fontSize: '8rem',
    color: TEXT_DIM,
  },

  // V401.75: Activity Chart mit Y-Achse
  activityChartContainer: {
    display: 'flex',
    flexDirection: 'row',
    marginTop: '8rem',
  },

  activityYAxis: {
    display: 'flex',
    flexDirection: 'column',
    justifyContent: 'space-between',
    alignItems: 'flex-end',
    height: '32rem',
    marginRight: '6rem',
  },

  activityYLabel: {
    fontSize: '8rem',
    color: TEXT_DIM,
    lineHeight: '1',
  },

  activityChartArea: {
    flex: '1 1 0%',
    position: 'relative',
    height: '32rem',
  },

  activityGridLines: {
    position: 'absolute',
    top: '0rem',
    left: '0rem',
    right: '0rem',
    bottom: '0rem',
  },

  activityGridLine: {
    position: 'absolute',
    left: '0rem',
    right: '0rem',
    height: '1rem',
    background: 'rgba(255, 255, 255, 0.08)',
  },

  activityBarsContainer: {
    display: 'flex',
    alignItems: 'flex-end',
    height: '32rem',
  },

  // V401.72: Trend Badge (neben Card Title)
  trendBadge: {
    display: 'flex',
    alignItems: 'center',
    fontSize: '10rem',
    fontWeight: 600,
  },

  trendBadgePositive: {
    color: TEAL_LIGHT,
  },

  trendBadgeNegative: {
    color: '#ef4444',
  },

  trendBadgeNeutral: {
    color: TEXT_SECONDARY,
  },

  trendBadgeIcon: {
    marginRight: '4rem',
  },

  // V401.72: Zone List Item für Overview
  // V401.74: Kompakteres Padding
  zoneListItem: {
    display: 'flex',
    alignItems: 'center',
    padding: '5rem 0',
    borderBottom: `1rem solid ${BORDER}`,
  },

  zoneListItemLast: {
    borderBottom: 'none',
  },

  // V401.74: Groesserer Farbpunkt
  zoneListDot: {
    width: '10rem',
    height: '10rem',
    borderRadius: '0',
    marginRight: '8rem',
    flexShrink: 0,
  },

  // V401.77: Feste Breite + flexShrink: 0 fuer Alignment-Konsistenz
  zoneListName: {
    fontSize: '11rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
    width: '80rem',
    flexShrink: 0,
    marginRight: '8rem',
    whiteSpace: 'nowrap',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
  },

  // V401.77: minWidth fuer Bar-Sichtbarkeit bei langen Namen
  zoneListBar: {
    position: 'relative',
    flex: '1 1 0%',
    minWidth: '30rem',
    height: '8rem',
    background: 'rgba(255, 255, 255, 0.15)',
    borderRadius: '0',
    marginRight: '8rem',
  },

  // V401.74: Angepasste Hoehe
  zoneListBarFill: {
    position: 'absolute',
    top: '0rem',
    left: '0rem',
    height: '8rem',
    borderRadius: '0',
  },

  // V401.77: Feste Breite + flexShrink: 0
  zoneListStatsRow: {
    display: 'flex',
    alignItems: 'center',
    width: '54rem',
    flexShrink: 0,
    marginRight: '6rem',
  },

  // V401.77: Feste Breite + flexShrink: 0
  zoneListStatItem: {
    display: 'flex',
    alignItems: 'center',
    width: '24rem',
    flexShrink: 0,
    marginRight: '8rem',
  },

  zoneListStatItemLast: {
    marginRight: '0rem',
  },

  zoneListStatIcon: {
    width: '16rem',
    height: '16rem',
    marginRight: '3rem',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
  },

  zoneListStatValue: {
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    fontWeight: 500,
  },

  // V401.77: Feste Breite + flexShrink: 0
  zoneListPercent: {
    fontSize: '10rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
    width: '32rem',
    flexShrink: 0,
    textAlign: 'right' as const,
  },
};


// =============================================================================
// ICONS
// =============================================================================

// V401.61: Header icon — gleiches Design wie DepotMiniIcon, skaliert auf 22x22
const DepotIcon = () => (
  <svg width="22" height="22" viewBox="0 0 16 16" fill="none" stroke="white" strokeWidth="1.8">
    <path d="M2 6l6-4 6 4v8H2V6z" />
    <rect x="5" y="10" width="2.5" height="4" fill="white" stroke="none" />
    <rect x="8.5" y="10" width="2.5" height="4" fill="white" stroke="none" />
  </svg>
);

// V401.75: Current Assignment Icon (Checkmark im Kreis)
const CurrentAssignmentIcon = ({ color = TEAL_LIGHT }: { color?: string }) => (
  <svg width="14" height="14" viewBox="0 0 14 14" fill="none" stroke={color} strokeWidth="1.5">
    <circle cx="7" cy="7" r="5.5" />
    <path d="M4.5 7l2 2 3.5-3.5" />
  </svg>
);

// V401.62: Mini icons for zone card subtitle (18x18, strokeWidth 2)
const DepotMiniIcon = ({ color = 'currentColor' }: { color?: string }) => (
  <svg width="18" height="18" viewBox="0 0 16 16" fill="none" stroke={color} strokeWidth="2">
    <path d="M2 6l6-4 6 4v8H2V6z" />
    <rect x="5" y="10" width="2.5" height="4" fill={color} stroke="none" />
    <rect x="8.5" y="10" width="2.5" height="4" fill={color} stroke="none" />
  </svg>
);

// V401.62: Line/Route icon - path with stops (18x18, strokeWidth 2)
const LineMiniIcon = ({ color = 'currentColor' }: { color?: string }) => (
  <svg width="18" height="18" viewBox="0 0 16 16" fill="none" stroke={color} strokeWidth="2">
    <path d="M3 12V4" />
    <path d="M3 4h10v8" />
    <circle cx="3" cy="4" r="1.5" fill={color} stroke="none" />
    <circle cx="13" cy="12" r="1.5" fill={color} stroke="none" />
    <circle cx="8" cy="4" r="1" fill={color} stroke="none" />
  </svg>
);

const CloseIcon = () => (
  <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="rgba(255, 255, 255, 0.7)" strokeWidth="1.5">
    <path d="M1 1l8 8M9 1l-8 8" />
  </svg>
);

// V401.72: Trend Icons — V401.75: Aktuell nicht verwendet, fuer zukuenftige Features aufbewahrt
// const TrendUpIcon = ({ color = TEAL_LIGHT }: { color?: string }) => (
//   <svg width="14" height="14" viewBox="0 0 14 14" fill="none" stroke={color} strokeWidth="2">
//     <path d="M2 10L7 5L9 7L12 4" />
//     <path d="M8 4H12V8" />
//   </svg>
// );
// const TrendDownIcon = ({ color = '#ef4444' }: { color?: string }) => (
//   <svg width="14" height="14" viewBox="0 0 14 14" fill="none" stroke={color} strokeWidth="2">
//     <path d="M2 4L7 9L9 7L12 10" />
//     <path d="M8 10H12V6" />
//   </svg>
// );
// const TrendNeutralIcon = ({ color = TEXT_SECONDARY }: { color?: string }) => (
//   <svg width="14" height="14" viewBox="0 0 14 14" fill="none" stroke={color} strokeWidth="2">
//     <path d="M2 7H12" />
//     <path d="M9 4L12 7L9 10" />
//   </svg>
// );

const PlusIcon = () => (
  <svg width="12" height="12" viewBox="0 0 12 12" fill="none" stroke="white" strokeWidth="2" strokeLinecap="square">
    <path d="M6 1v10M1 6h10" />
  </svg>
);

// ============================================
// TRANSPORT ICONS - V413.23
// Mixed Icon Libraries: MDI, Iconoir, Lucide, Tabler
// ============================================

// V443.23: Bus/Tram/Metro durch TTE-eigene Icons ersetzt (konsistent mit transit-operations).
// Alle rects mit rx durch path+Q ersetzt (Cohtml ignoriert rx auf rect).
const BusIcon = () => (
  <svg width="24" height="24" viewBox="0 0 64 64" fill="none"
    stroke="#ffffff" strokeWidth="4" strokeLinecap="round" strokeLinejoin="round">
    <path d="M21 6 L43 6 Q52 6 52 15 L52 41 Q52 50 43 50 L21 50 Q12 50 12 41 L12 15 Q12 6 21 6 Z" />
    <path d="M26 12 H38" />
    <path d="M22 17 L42 17 Q45 17 45 20 L45 29 Q45 32 42 32 L22 32 Q19 32 19 29 L19 20 Q19 17 22 17 Z" />
    <circle cx="21" cy="41" r="2" fill="#ffffff" stroke="none" />
    <circle cx="43" cy="41" r="2" fill="#ffffff" stroke="none" />
    <path d="M12 21 a4 4 0 0 0 0 8" />
    <path d="M52 21 a4 4 0 0 1 0 8" />
    <path d="M16 50 v3 a4.5 4.5 0 0 0 9 0 v-3" />
    <path d="M39 50 v3 a4.5 4.5 0 0 0 9 0 v-3" />
  </svg>
);

const TramIcon = () => (
  <svg width="24" height="24" viewBox="0 0 64 64" fill="none"
    stroke="#ffffff" strokeWidth="4" strokeLinecap="round" strokeLinejoin="round">
    <path d="M20 14 Q22 9 27 9 H37 Q42 9 44 14" />
    <path d="M28 9 H36 L35 18 H29 Z" />
    <path d="M24 18 L40 18 Q49 18 49 27 L49 45 Q49 54 40 54 L24 54 Q15 54 15 45 L15 27 Q15 18 24 18 Z" />
    <path d="M25 25 L39 25 Q42 25 42 28 L42 35 Q42 38 39 38 L25 38 Q22 38 22 35 L22 28 Q22 25 25 25 Z" />
    <circle cx="23" cy="46" r="2" fill="#ffffff" stroke="none" />
    <circle cx="41" cy="46" r="2" fill="#ffffff" stroke="none" />
    <path d="M22 54 L18 61" />
    <path d="M42 54 L46 61" />
  </svg>
);

// V443.23: Metro aus transit-operations (Tunnelbogen + Kapselfront + Kupplung)
const MetroIcon = () => (
  <svg width="24" height="24" viewBox="0 0 18 18" fill="none">
    <path d="M2 14.5 L2 9 C2 4.8 5 2.5 9 2.5 C13 2.5 16 4.8 16 9 L16 14.5" stroke="#ffffff" strokeWidth="1.1" strokeLinecap="round" opacity="0.4" />
    <path d="M4.8 14.2 L4.8 7.8 C4.8 5.8 6.4 4.8 9 4.8 C11.6 4.8 13.2 5.8 13.2 7.8 L13.2 14.2" stroke="#ffffff" strokeWidth="1.35" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M5.4 9 L12.6 9" stroke="#ffffff" strokeWidth="1.1" strokeLinecap="round" />
    <path d="M7.6 5 L7.6 9" stroke="#ffffff" strokeWidth="0.85" strokeLinecap="round" opacity="0.35" />
    <path d="M10.4 5 L10.4 9" stroke="#ffffff" strokeWidth="0.85" strokeLinecap="round" opacity="0.35" />
    <circle cx="6.6" cy="11.5" r="1" fill="#ffffff" />
    <circle cx="11.4" cy="11.5" r="1" fill="#ffffff" />
    <path d="M8.3 14.2 L8.3 15 M9.7 14.2 L9.7 15" stroke="#ffffff" strokeWidth="1.1" strokeLinecap="round" />
    <path d="M7.8 15 L10.2 15" stroke="#ffffff" strokeWidth="1.1" strokeLinecap="round" />
    <path d="M2.5 16 L15.5 16" stroke="#ffffff" strokeWidth="1.0" strokeLinecap="round" />
    <path d="M4 15.4 L4 16.6 M7 15.4 L7 16.6 M10 15.4 L10 16.6 M13 15.4 L13 16.6" stroke="#ffffff" strokeWidth="0.9" strokeLinecap="round" opacity="0.5" />
  </svg>
);

// Tabler train (stroke) - MIT License
// Source: https://tabler.io/icons - Side view
const TrainIcon = () => (
  <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="#ffffff" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M21 13c0 -3.87 -3.37 -7 -10 -7h-8" />
    <path d="M3 15h16a2 2 0 0 0 2 -2" />
    <path d="M3 6v5h17.5" />
    <path d="M3 11v4" />
    <path d="M8 11v-5" />
    <path d="M13 11v-4.5" />
    <path d="M3 19h18" />
  </svg>
);

// Tabler ship (stroke) - MIT License
// Source: https://tabler.io/icons - Side view with waves
const FerryIcon = () => (
  <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="#ffffff" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M2 20a2.4 2.4 0 0 0 2 1a2.4 2.4 0 0 0 2 -1a2.4 2.4 0 0 1 2 -1a2.4 2.4 0 0 1 2 1a2.4 2.4 0 0 0 2 1a2.4 2.4 0 0 0 2 -1a2.4 2.4 0 0 1 2 -1a2.4 2.4 0 0 1 2 1a2.4 2.4 0 0 0 2 1a2.4 2.4 0 0 0 2 -1" />
    <path d="M4 18l-1 -5h18l-2 4" />
    <path d="M5 13v-6h8l4 6" />
    <path d="M7 7v-4h-1" />
  </svg>
);

// Tabler plane (stroke) - MIT License
// Source: https://tabler.io/icons - Side view
const AirplaneIcon = () => (
  <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="#ffffff" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M16 10h4a2 2 0 0 1 0 4h-4l-4 7h-3l2 -7h-4l-2 2h-3l2 -4l-2 -4h3l2 2h4l-2 -7h3l4 7" />
  </svg>
);

// Tabler clock (stroke) - MIT License
// Source: https://tabler.io/icons - Fallback for unknown transit types
const TransitIcon = () => (
  <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="#ffffff" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M12 12m-9 0a9 9 0 1 0 18 0a9 9 0 1 0 -18 0" />
    <path d="M12 7l0 5l3 3" />
  </svg>
);

// Transport type to icon mapping
const getTransportIcon = (type?: string) => {
  switch (type) {
    case 'bus': return <BusIcon />;
    case 'tram': return <TramIcon />;
    case 'metro': return <MetroIcon />;
    case 'train': return <TrainIcon />;
    case 'ferry': return <FerryIcon />;
    case 'airplane': return <AirplaneIcon />;
    default: return <TransitIcon />;
  }
};

// V400.99: Horizontale drei Punkte als SVG
// Props-basiert für Hover-Farbwechsel (Cohtml unterstützt currentColor nicht)
const MoreIcon = ({ color = TEXT_SECONDARY }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 16 16" fill={color}>
    <circle cx="3" cy="8" r="1.5" />
    <circle cx="8" cy="8" r="1.5" />
    <circle cx="13" cy="8" r="1.5" />
  </svg>
);

// V403.2: Shape edit icon (polygon with vertex handles)
const ShapeEditIcon = ({ color = TEXT_SECONDARY }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 16 16" fill="none" xmlns="http://www.w3.org/2000/svg" style={{ pointerEvents: 'none' }}>
    <path
      d="M3 12L8 3L13 12H3Z"
      stroke={color}
      strokeWidth="1.5"
      strokeLinejoin="round"
      fill="none"
    />
    <circle cx="3" cy="12" r="1.5" fill={color} />
    <circle cx="8" cy="3" r="1.5" fill={color} />
    <circle cx="13" cy="12" r="1.5" fill={color} />
  </svg>
);

// V403.2: Close/stop editing icon (X)
const CloseEditIcon = ({ color = 'rgba(239, 68, 68, 1)' }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 16 16" fill="none" xmlns="http://www.w3.org/2000/svg" style={{ pointerEvents: 'none' }}>
    <path
      d="M4 4L12 12M12 4L4 12"
      stroke={color}
      strokeWidth="2"
      strokeLinecap="round"
    />
  </svg>
);

// V400.97: EditIcon + TrashIcon removed — zone cards use text-only buttons

// =============================================================================
// COMPONENT
// =============================================================================
interface DepotZonesPanelProps {
  onClose: () => void;
  selectedLineId?: number | null;
  selectedLineName?: string;
  onHideTransitPanel?: (hide: boolean) => void;  // V400.59: Hide transit panel (drawing OR zones tab)
}

type TabType = 'overview' | 'zones' | 'assign';

export default function DepotZonesPanel({ onClose, selectedLineId, selectedLineName, onHideTransitPanel }: DepotZonesPanelProps) {
  const locale = useContext(LocaleContext);
  // V400.49: Default to 'zones' tab (more useful start than 'overview')
  const [activeTab, setActiveTab] = useState<TabType>(selectedLineId ? 'assign' : 'zones');

  // Feature toggle — from backend
  const depotZonesEnabled = useValue(depotZonesEnabled$);

  // V413.35b: Simple cooldown ref to prevent rapid toggling
  const lastToggleTimeRef = useRef(0);
  const TOGGLE_COOLDOWN_MS = 500;

  // Live-Daten vom Backend
  const availableZonesJson = useValue(availableDepotZones$);
  const depotZones: DepotZone[] = useMemo(() => {
    try {
      const parsed = JSON.parse(availableZonesJson);
      return Array.isArray(parsed) ? parsed : [];
    } catch {
      return [];
    }
  }, [availableZonesJson]);

  // V400.43: Drawing state from backend
  const drawingStateJson = useValue(depotZoneDrawingState$);
  const drawingState: DrawingState = useMemo(() => {
    try {
      return JSON.parse(drawingStateJson);
    } catch {
      // V412.3: isPending entfernt (war immer false)
      return { isDrawing: false, pointCount: 0, maxPoints: 20, minPoints: 3 };
    }
  }, [drawingStateJson]);

  // Assign tab: null = nothing chosen yet, 0 = "no zone", >0 = zone id
  const [selectedZoneId, setSelectedZoneId] = useState<number | null>(null);

  // Current line's zone assignment (loaded from backend)
  const [currentLineZoneId, setCurrentLineZoneId] = useState<number | null>(null);

  // V400.105: Transport type for dynamic icon
  const [selectedLineType, setSelectedLineType] = useState<string>('transit');

  // Loading state for assign button
  const [isAssigning, setIsAssigning] = useState(false);

  // V400.46: Delete confirmation state
  const [deleteConfirmZoneId, setDeleteConfirmZoneId] = useState<number | null>(null);

  // V400.85: Edit zone state
  const [editingZoneId, setEditingZoneId] = useState<number | null>(null);
  const [editName, setEditName] = useState<string>('');
  const [editColorIndex, setEditColorIndex] = useState<number>(0);
  const editInputRef = useRef<HTMLInputElement>(null);

  // V400.97-fix: Memoized zone ID set for O(1) existence checks
  const zoneIds = useMemo(() => new Set(depotZones.map(z => z.id)), [depotZones]);

  // V401.55: Prepared zone data with memoized activity arrays
  // PERFORMANCE: Prevents array recalculation on every render (hover, expand, tab change)
  // Without this: 10 zones × 60 FPS = 600 unnecessary array operations/second
  const preparedZones: PreparedZone[] = useMemo(() => {
    return depotZones.map(zone => {
      const rawHistory = zone.activityHistory ?? [];
      // 12 history values (padded with zeros if needed)
      const activityData = rawHistory.length >= 12
        ? rawHistory.slice(-12)
        : [...Array(12 - rawHistory.length).fill(0), ...rawHistory];
      // V401.57: Live value from zone stats
      const liveValue = zone.activeVehicles ?? 0;
      // V401.57: 13 values for display (history + live)
      const displayData = [...activityData, liveValue];
      return {
        ...zone,
        activityData,
        displayData,
        liveValue,
      };
    });
  }, [depotZones]);

  // V400.46: Reset delete confirmation when zone-list changes
  // V400.97-fix: Also reset expanded/editing if zone was deleted (stale state prevention)
  useEffect(() => {
    // Reset delete confirmation (original V400.46 behavior)
    setDeleteConfirmZoneId(prev => (prev !== null && !zoneIds.has(prev)) ? null : prev);

    // V400.97-fix: Clear expandedZoneId if that zone no longer exists
    setExpandedZoneId(prev => (prev !== null && !zoneIds.has(prev)) ? null : prev);

    // V400.97-fix: Clear editingZoneId if that zone no longer exists
    setEditingZoneId(prev => {
      if (prev !== null && !zoneIds.has(prev)) {
        // Zone was deleted while editing — clear edit form state
        setEditName('');
        setEditColorIndex(0);
        return null;
      }
      return prev;
    });
  }, [zoneIds]);

  // V400.97: Expanded zone card
  const [expandedZoneId, setExpandedZoneId] = useState<number | null>(null);

  const t = useCallback((key: string, fallback?: string) =>
    getString(locale, key) || fallback || key, [locale]);

  const handleTabChange = useCallback((tab: TabType) => {
    // V412.3: Cancel drawing when leaving zones tab
    if (drawingState.isDrawing && tab !== 'zones') {
      trigger('C2VM.TLE', 'tle.cancelDepotZoneDrawing', '');
    }
    setActiveTab(tab);
  }, [drawingState.isDrawing]);

  // V413.35b: Simple cooldown-based toggle handler
  const handleToggleFeature = useCallback(() => {
    const now = Date.now();
    if (now - lastToggleTimeRef.current < TOGGLE_COOLDOWN_MS) {
      // Still in cooldown - ignore click
      return;
    }
    lastToggleTimeRef.current = now;
    trigger('C2VM.TLE', 'tle.setDepotZonesEnabled', !depotZonesEnabled);
  }, [depotZonesEnabled]);

  // V400.43: Start zone drawing via backend
  const handleAddZone = useCallback(() => {
    trigger('C2VM.TLE', 'tle.startDepotZoneDrawing', '');
  }, []);

  // V400.43: Cancel zone drawing
  const handleCancelDrawing = useCallback(() => {
    trigger('C2VM.TLE', 'tle.cancelDepotZoneDrawing', '');
  }, []);

  // V400.85: Start editing a zone
  const handleStartEdit = useCallback((zone: DepotZone) => {
    // Mutual Exclusion: Cancel any pending delete
    setDeleteConfirmZoneId(null);
    // V403.4: Stop shape editing if active
    if (drawingState.isEditing) {
      trigger('C2VM.TLE', 'tle.stopZoneEditing');
    }
    // Set edit state
    setEditingZoneId(zone.id);
    setEditName(zone.name);
    setEditColorIndex(getColorIndexFromHex(zone.color));
  }, [drawingState.isEditing]);

  // V403: Start map-based zone shape editing (vertex manipulation)
  const handleStartZoneShapeEdit = useCallback((zoneId: number) => {
    // V403.4: Close name/color edit panel if open
    setEditingZoneId(null);
    setEditName('');
    setEditColorIndex(0);
    trigger('C2VM.TLE', 'tle.startZoneEditing', zoneId);
  }, []);

  // V403: Stop map-based zone shape editing
  const handleStopZoneShapeEdit = useCallback(() => {
    trigger('C2VM.TLE', 'tle.stopZoneEditing');
  }, []);

  // V400.85: Cancel editing
  const handleCancelEdit = useCallback(() => {
    setEditingZoneId(null);
    setEditName('');
    setEditColorIndex(0);
  }, []);

  // V400.85: Save zone edits
  // V400.86: Zone-existence check (race condition — zone may have been deleted while editing)
  const handleSaveEdit = useCallback(() => {
    if (editingZoneId === null) return;

    // Guard: zone may have been deleted by another action while edit panel was open
    if (!depotZones.some(z => z.id === editingZoneId)) {
      handleCancelEdit();
      return;
    }

    // Validate: trim, not empty, max 32 chars
    const trimmedName = editName.trim();
    if (trimmedName.length === 0) {
      // Silently cancel — user sees no change
      handleCancelEdit();
      return;
    }
    const finalName = Array.from(trimmedName).slice(0, 32).join(''); // V443.43: codepoint-safe (Surrogate-Bugklasse)

    // Send to backend (order matters: rename first, then color)
    trigger('C2VM.TLE', 'tle.renameDepotZone',
      JSON.stringify({ zoneId: editingZoneId, name: finalName }));
    trigger('C2VM.TLE', 'tle.setDepotZoneColor',
      JSON.stringify({ zoneId: editingZoneId, colorIndex: editColorIndex }));

    handleCancelEdit();
  }, [editingZoneId, editName, editColorIndex, handleCancelEdit, depotZones]);

  // V400.85: Select color in edit mode
  const handleSelectColor = useCallback((colorIndex: number) => {
    setEditColorIndex(colorIndex);
  }, []);

  // V400.97: Toggle expanded zone card
  const handleToggleExpand = useCallback((zoneId: number) => {
    setExpandedZoneId(prev => prev === zoneId ? null : zoneId);
  }, []);

  // V400.46: Delete zone (with confirmation)
  const handleDeleteZone = useCallback((zoneId: number) => {
    trigger('C2VM.TLE', 'tle.deleteDepotZone', JSON.stringify({ zoneId }));
    setDeleteConfirmZoneId(null);
  }, []);

  // V400.85: MODIFIED — Add mutual exclusion with edit
  const handleRequestDelete = useCallback((zoneId: number) => {
    setEditingZoneId(null);  // V400.85: Close edit if open
    setEditName('');
    setEditColorIndex(0);

    // V403.1: Shape-Editing stoppen bevor Delete
    if (drawingState.isEditing && drawingState.editingZoneId === zoneId) {
      trigger('C2VM.TLE', 'tle.stopZoneEditing');
    }

    setDeleteConfirmZoneId(zoneId);
  }, [drawingState.isEditing, drawingState.editingZoneId]);

  // V400.46: Cancel delete confirmation
  const handleCancelDelete = useCallback(() => {
    setDeleteConfirmZoneId(null);
  }, []);

  // V401.43: Toggle allow unrestricted lines
  const handleToggleAllowUnrestricted = useCallback((zoneId: number, currentValue: boolean) => {
    trigger('C2VM.TLE', 'tle.setZoneAllowUnrestricted', zoneId, !currentValue);
  }, []);

  // V412.3: Safe close handler — cancels drawing if active
  const handleSafeClose = useCallback(() => {
    if (drawingState.isDrawing) {
      trigger('C2VM.TLE', 'tle.cancelDepotZoneDrawing', '');
    }
    // V403.4: Stop editing if active
    if (drawingState.isEditing) {
      trigger('C2VM.TLE', 'tle.stopZoneEditing');
    }
    onClose();
  }, [drawingState.isDrawing, drawingState.isEditing, onClose]);

  // Select zone — always set (no toggle-deselect)
  const handleSelectZone = useCallback((zoneId: number) => {
    setSelectedZoneId(zoneId);
  }, []);

  // V400.43 Step 0: handleSelectNoZone — always set to 0 (no toggle)
  const handleSelectNoZone = useCallback(() => {
    setSelectedZoneId(0);
  }, []);

  // Assign handler — real backend call
  const handleAssignZone = useCallback(async () => {
    if (selectedZoneId === null || !selectedLineId) return;

    setIsAssigning(true);
    try {
      // selectedLineId IS the Entity.Index — pass directly to backend
      const success = await call(
        'C2VM.TLE',
        'tle.setLineDepotZone',
        selectedLineId,
        selectedZoneId  // 0 = no zone, >0 = zone ID
      );

      if (success) {
        setCurrentLineZoneId(selectedZoneId);
      } else {
        console.warn(`[DepotZones] Failed to assign zone - backend returned false`);
      }
    } catch (err) {
      console.error('[DepotZones] Failed to assign depot zone:', err);
    } finally {
      setIsAssigning(false);
    }
  }, [selectedZoneId, selectedLineId]);

  // Load current zone assignment when switching to Assign tab
  // V400.47: isMounted guard prevents state updates after unmount
  useEffect(() => {
    let isMounted = true;

    if (selectedLineId && activeTab === 'assign') {
      // V426.97 (F4-1): selectedZoneId/currentLineZoneId SYNCHRON nullen BEVOR der async
      // getLineDepotZone-Call startet. Sonst zeigt/sendet die NEUE Linie während des In-Flight-Fensters
      // noch die Zone der ALTEN Linie (Race bei schnellem Linienwechsel → stille Falsch-Zuweisung).
      // null deaktiviert zugleich den Submit-Pfad (handleAssignZone returnt bei selectedZoneId===null),
      // bis der Call den echten Wert liefert. Kurzer, korrekter Flicker statt falscher Zuweisung.
      setSelectedZoneId(null);
      setCurrentLineZoneId(null);
      call('C2VM.TLE', 'tle.getLineDepotZone', selectedLineId)
        .then((result: unknown) => {
          if (!isMounted) return;
          const zoneId = result as number;
          setCurrentLineZoneId(zoneId);
          setSelectedZoneId(zoneId > 0 ? zoneId : 0); // Pre-select current zone
        })
        .catch(() => {
          if (!isMounted) return;
          setCurrentLineZoneId(null);
          setSelectedZoneId(null);
        });
    }

    return () => {
      isMounted = false;
    };
  }, [selectedLineId, activeTab]);

  // V400.105: Load line transport type when line is selected
  // WICHTIG: Nur selectedLineId als Dependency, NICHT activeTab!
  // Der Typ ändert sich nicht beim Tab-Wechsel, nur bei Linienwechsel.
  useEffect(() => {
    let isMounted = true;

    if (selectedLineId) {
      call('C2VM.TLE', 'tle.getLineTransportType', selectedLineId)
        .then((result: unknown) => {
          if (!isMounted) return;
          const typeStr = result as string;
          setSelectedLineType(typeStr || 'transit');
        })
        .catch(() => {
          if (!isMounted) return;
          setSelectedLineType('transit');
        });
    } else {
      setSelectedLineType('transit');
    }

    return () => {
      isMounted = false;
    };
  }, [selectedLineId]);

  // V400.43: Panel open/close lifecycle — notify backend for overlay
  useEffect(() => {
    trigger('C2VM.TLE', 'tle.setDepotZonesPanelOpen', true);
    return () => {
      // V400.47: Cancel any active drawing BEFORE closing panel
      trigger('C2VM.TLE', 'tle.cancelDepotZoneDrawing', '');
      // V403.2: Stop zone editing when panel closes
      trigger('C2VM.TLE', 'tle.stopZoneEditing');
      trigger('C2VM.TLE', 'tle.setDepotZonesPanelOpen', false);
    };
  }, []);

  // V400.72: Tab-based overlay visibility — only show overlay when Zones tab is active
  useEffect(() => {
    const isZonesTab = activeTab === 'zones';
    trigger('C2VM.TLE', 'tle.setDepotZoneOverlayVisible', isZonesTab);
    return () => {
      trigger('C2VM.TLE', 'tle.setDepotZoneOverlayVisible', false);
    };
  }, [activeTab]);

  // V400.85: Focus input when edit panel opens (autoFocus nicht zuverlässig in Cohtml)
  // V400.86: Cleanup timer to prevent memory leak on rapid re-renders
  useEffect(() => {
    if (editingZoneId !== null && editInputRef.current) {
      const timer = setTimeout(() => editInputRef.current?.focus(), 50);
      return () => clearTimeout(timer);
    }
  }, [editingZoneId]);

  // V400.85: Clear edit state when switching tabs
  // V403.2: Also stop zone editing when leaving zones tab
  useEffect(() => {
    if (activeTab !== 'zones') {
      setEditingZoneId(null);
      setEditName('');
      setEditColorIndex(0);
      setDeleteConfirmZoneId(null);
      trigger('C2VM.TLE', 'tle.stopZoneEditing');
    }
  }, [activeTab]);

  // V412.3: Hide Transit Panel when drawing OR when Zones tab is active
  useEffect(() => {
    const shouldHide = drawingState.isDrawing || activeTab === 'zones';
    onHideTransitPanel?.(shouldHide);

    // V400.60: Cleanup — ensure transit panel is shown when this panel unmounts
    return () => {
      onHideTransitPanel?.(false);
    };
  }, [drawingState.isDrawing, activeTab, onHideTransitPanel]);

  // Stats from real data
  // V401.72: Extended dashboard stats
  const stats = useMemo(() => {
    const totalZones = depotZones.length;
    const totalDepots = depotZones.reduce((sum, z) => sum + (z.depotCount ?? 0), 0);
    const totalLines = depotZones.reduce((sum, z) => sum + (z.lineCount ?? 0), 0);

    // V401.72: Neue Aggregationen
    const totalActiveVehicles = depotZones.reduce((sum, z) => sum + (z.activeVehicles ?? 0), 0);
    const totalMaxVehicles = depotZones.reduce((sum, z) => sum + (z.maxVehicles ?? 0), 0);

    // Auslastung in %
    const utilization = totalMaxVehicles > 0
      ? Math.round((totalActiveVehicles / totalMaxVehicles) * 100)
      : 0;

    // V401.73: Korrekte Aggregation mit Padding (wie preparedZones)
    // Index 0 = -48h (aelteste), Index 11 = -4h (neueste historical)
    const aggregatedHistory: number[] = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    depotZones.forEach(z => {
      const rawHistory = z.activityHistory ?? [];
      // GLEICHE LOGIK wie preparedZones: Padding vorne, echte Daten hinten
      const paddedHistory = rawHistory.length >= 12
        ? rawHistory.slice(-12)
        : [...Array(12 - rawHistory.length).fill(0), ...rawHistory];
      for (let i = 0; i < 12; i++) {
        aggregatedHistory[i] += paddedHistory[i];
      }
    });

    // Trend: Letzte 6 Buckets (24h) vs vorherige 6 Buckets (24h)
    const recent = aggregatedHistory.slice(6).reduce((a, b) => a + b, 0);
    const previous = aggregatedHistory.slice(0, 6).reduce((a, b) => a + b, 0);
    const trendPercent = previous > 0
      ? Math.round(((recent - previous) / previous) * 100)
      : 0;

    // EXPLIZITER TYPE fuer TypeScript
    const trendDirection: 'up' | 'down' | 'neutral' =
      trendPercent > 5 ? 'up' : trendPercent < -5 ? 'down' : 'neutral';

    // SAFE MAX: reduce statt Math.max(...array) um Stack Overflow zu vermeiden
    const maxHistoryValue = aggregatedHistory.reduce((max, val) => val > max ? val : max, 1);

    return {
      totalZones,
      totalDepots: totalZones > 0 ? totalDepots : ('--' as string | number),
      totalLines: totalZones > 0 ? totalLines : ('--' as string | number),
      avgDepots: totalZones > 0 && totalDepots > 0
        ? (totalDepots / totalZones).toFixed(1)
        : '--',
      // V401.72: Neue Stats
      totalActiveVehicles,
      totalMaxVehicles,
      utilization,
      aggregatedHistory,
      maxHistoryValue,
      trendPercent,
      trendDirection,
    };
  }, [depotZones]);

  // V400.43 Step 0: hasRealStats — hide efficiency block when no real data
  const hasRealStats = typeof stats.totalLines === 'number' && typeof stats.totalDepots === 'number';

  // =========================================================================
  // RENDER
  // =========================================================================
  return (
    <div style={S.panel}>
      <div style={S.inner}>

        {/* ---- HEADER ---- */}
        <div style={S.header}>
          <div style={S.headerLeft}>
            <div style={S.headerIconBox}><DepotIcon /></div>
            <div style={S.headerTitleGroup}>
              <div style={S.headerTitleText}>{t('DEPOT_ZONES_Title', 'Depot Zonen')}</div>
              {/* V400.88: Linienname immer sichtbar wenn ausgewählt */}
              {selectedLineName && (
                <div style={S.headerSubtitle}>{selectedLineName}</div>
              )}
            </div>
          </div>
          <CloseButton onClick={handleSafeClose}>
            <CloseIcon />
          </CloseButton>
        </div>

        {/* ---- TABS ---- */}
        <div style={S.tabBar}>
          {(['overview', 'zones', 'assign'] as TabType[]).map(tab => (
            <TabButton
              key={tab}
              $active={activeTab === tab}
              onClick={() => handleTabChange(tab)}
            >
              {tab === 'overview' && t('DEPOT_ZONES_TabOverview', 'Übersicht')}
              {tab === 'zones' && t('DEPOT_ZONES_TabZones', 'Zonen')}
              {tab === 'assign' && t('DEPOT_ZONES_TabAssign', 'Zuweisen')}
            </TabButton>
          ))}
        </div>

        {/* ---- CONTENT ---- */}
        <div style={S.content}>

          {/* ============ OVERVIEW TAB (V401.72: Dashboard Redesign) ============ */}
          {activeTab === 'overview' && (
            <>
              {/* ========== HERO STATS (BEHALTEN) ========== */}
              <div style={S.statsRow}>
                <div style={S.statCell}>
                  <div style={S.statValue}>{stats.totalZones}</div>
                  <div style={S.statLabel}>{t('DEPOT_ZONES_Zones', 'Zonen')}</div>
                </div>
                <div style={S.statCell}>
                  <div style={S.statValue}>{stats.totalDepots}</div>
                  <div style={S.statLabel}>{t('DEPOT_ZONES_Depots', 'Depots')}</div>
                </div>
                <div style={S.statCell}>
                  <div style={S.statValue}>{stats.totalLines}</div>
                  <div style={S.statLabel}>{t('DEPOT_ZONES_Lines', 'Linien')}</div>
                </div>
              </div>

              {/* ========== V418.63: GLOBAL FEATURE TOGGLE (moved from Assign tab) ========== */}
              <FeatureCard
                $active={depotZonesEnabled}
                onClick={handleToggleFeature}
              >
                <div style={S.featureCardRow}>
                  {/* Toggle Switch */}
                  <div style={m(S.featureToggle, depotZonesEnabled ? S.featureToggleActive : {})}>
                    <div style={m(S.featureToggleKnob, depotZonesEnabled ? S.featureToggleKnobActive : {})} />
                  </div>

                  {/* Info */}
                  <div style={S.featureInfo}>
                    <div style={m(S.featureTitle, depotZonesEnabled ? S.featureTitleActive : {})}>
                      {t('DEPOT_ZONES_FeatureTitle', 'Zonenbindung')}
                    </div>
                    <div style={S.featureDesc}>
                      {t('DEPOT_ZONES_FeatureDesc', 'Fahrzeuge werden nur aus Depots der zugewiesenen Zone geholt')}
                    </div>
                  </div>

                  {/* Status Badge */}
                  <div style={m(S.featureStatus, depotZonesEnabled ? S.featureStatusOn : S.featureStatusOff)}>
                    {depotZonesEnabled ? t('DEPOT_ZONES_On', 'An') : t('DEPOT_ZONES_Off', 'Aus')}
                  </div>
                </div>
              </FeatureCard>

              {/* ========== SYSTEM STATUS CARD ========== */}
              {/* V401.75: System ist nur aktiv wenn Feature AN UND Zonen existieren */}
              {(() => { const isSystemActive = depotZonesEnabled && stats.totalZones > 0; return (
              <div style={S.dashboardCard}>
                <div style={S.dashboardCardHeader}>
                  <div style={S.dashboardCardTitle}>
                    {t('DEPOT_ZONES_SystemStatus', 'Systemstatus')}
                  </div>
                  <div style={m(
                    S.statusBadge,
                    isSystemActive ? S.statusBadgeActive : S.statusBadgeInactive
                  )}>
                    <div style={m(
                      S.statusDot,
                      isSystemActive ? S.statusDotActive : S.statusDotInactive
                    )} />
                    {isSystemActive
                      ? t('DEPOT_ZONES_Active', 'Aktiv')
                      : t('DEPOT_ZONES_Inactive', 'Inaktiv')
                    }
                  </div>
                </div>

                {/* Aktive Fahrzeuge */}
                <div style={S.dashboardStatRow}>
                  <div style={S.dashboardStatLabel}>
                    {t('DEPOT_ZONES_ActiveVehicles', 'Aktive Fahrzeuge')}
                  </div>
                  <div style={S.dashboardStatValue}>
                    {stats.totalActiveVehicles > 0 ? stats.totalActiveVehicles : '--'}
                  </div>
                </div>

                {/* Kapazitaet */}
                <div style={S.dashboardStatRow}>
                  <div style={S.dashboardStatLabel}>
                    {t('DEPOT_ZONES_Capacity', 'Gesamtkapazität')}
                  </div>
                  <div style={S.dashboardStatValue}>
                    {stats.totalMaxVehicles > 0 ? stats.totalMaxVehicles : '--'}
                  </div>
                </div>

                {/* Auslastung mit Progress Bar */}
                <div style={m(S.dashboardStatRow, S.dashboardStatRowLast)}>
                  <div style={S.dashboardStatLabel}>
                    {t('DEPOT_ZONES_Utilization', 'Auslastung')}
                  </div>
                  <div style={S.progressBarWrap}>
                    <div style={S.progressBarTrack}>
                      <div style={m(S.progressBarFill, {
                        width: `${stats.utilization}%`,
                        background: stats.utilization > 80 ? '#f59e0b'
                                  : stats.utilization > 50 ? TEAL
                                  : 'rgba(50, 210, 210, 0.5)',
                      })} />
                    </div>
                    <div style={S.progressBarLabel}>
                      {stats.totalMaxVehicles > 0 ? `${stats.utilization}%` : '--'}
                    </div>
                  </div>
                </div>
              </div>
              ); })()}

              {/* ========== ACTIVITY CARD (nur wenn Daten vorhanden) ========== */}
              {hasRealStats && stats.aggregatedHistory.some(v => v > 0) && (
                <div style={S.dashboardCard}>
                  <div style={S.dashboardCardHeader}>
                    <div style={S.dashboardCardTitle}>
                      {t('DEPOT_ZONES_Activity48h', '48H AKTIVITÄT')}
                    </div>
                    {/* V401.75: Trend Badge entfernt - nicht sinnvoll fuer Fahrzeuguebersicht */}
                  </div>

                  {/* V401.75: Activity Chart mit Y-Achse und Grid */}
                  <div style={S.activityChartContainer}>
                    {/* Y-Achse Labels */}
                    <div style={S.activityYAxis}>
                      <div style={S.activityYLabel}>
                        {stats.totalMaxVehicles > 0 ? stats.totalMaxVehicles : '--'}
                      </div>
                      <div style={S.activityYLabel}>
                        {stats.totalMaxVehicles > 0 ? Math.round(stats.totalMaxVehicles / 2) : '--'}
                      </div>
                      <div style={S.activityYLabel}>0</div>
                    </div>

                    {/* Chart Area */}
                    <div style={S.activityChartArea}>
                      {/* Grid Lines */}
                      <div style={S.activityGridLines}>
                        <div style={m(S.activityGridLine, { top: '0rem' })} />
                        <div style={m(S.activityGridLine, { top: '16rem' })} />
                        <div style={m(S.activityGridLine, { top: '32rem' })} />
                      </div>

                      {/* Bars */}
                      <div style={S.activityBarsContainer}>
                        {stats.aggregatedHistory.map((val, i) => {
                          const maxVal = stats.totalMaxVehicles > 0 ? stats.totalMaxVehicles : 1;
                          const barH = (val / maxVal) * 32;
                          const isLast = i === stats.aggregatedHistory.length - 1;
                          return (
                            <div
                              key={`spark-${i}`}
                              style={m(
                                S.miniSparklineBar,
                                isLast ? S.miniSparklineBarLast : {},
                                { height: `${Math.max(2, barH)}rem` }
                              )}
                            />
                          );
                        })}
                      </div>
                    </div>
                  </div>

                  {/* X-Achse */}
                  <div style={S.miniSparklineXAxis}>
                    <div style={S.miniSparklineXLabel}>-48h</div>
                    <div style={S.miniSparklineXLabel}>-24h</div>
                    <div style={S.miniSparklineXLabel}>{t('DEPOT_ZONES_Now', 'Jetzt')}</div>
                  </div>
                </div>
              )}

              {/* ========== ZONE LIST CARD (nur wenn Zonen vorhanden) ========== */}
              {depotZones.length > 0 && (
                <div style={m(S.dashboardCard, S.dashboardCardLast)}>
                  <div style={S.dashboardCardHeader}>
                    <div style={S.dashboardCardTitle}>
                      {t('DEPOT_ZONES_ZoneOverview', 'Zonen Übersicht')}
                    </div>
                  </div>

                  {depotZones.slice(0, 5).map((zone, i) => {
                    const zoneUtilization = (zone.maxVehicles ?? 0) > 0
                      ? Math.round(((zone.activeVehicles ?? 0) / (zone.maxVehicles ?? 1)) * 100)
                      : 0;
                    const isLastItem = depotZones.length <= 5 && i === depotZones.length - 1;

                    return (
                      <div
                        key={zone.id}
                        style={m(S.zoneListItem, isLastItem ? S.zoneListItemLast : {})}
                      >
                        <div style={m(S.zoneListDot, { background: zone.color })} />
                        <div style={S.zoneListName}>{zone.name}</div>
                        <div style={S.zoneListBar}>
                          <div style={m(S.zoneListBarFill, {
                            width: `${zoneUtilization}%`,
                            background: zone.color,
                          })} />
                        </div>
                        <div style={S.zoneListStatsRow}>
                          <div style={S.zoneListStatItem}>
                            <div style={S.zoneListStatIcon}>
                              <DepotMiniIcon color={TEXT_SECONDARY} />
                            </div>
                            <div style={S.zoneListStatValue}>{zone.depotCount ?? 0}</div>
                          </div>
                          <div style={m(S.zoneListStatItem, S.zoneListStatItemLast)}>
                            <div style={S.zoneListStatIcon}>
                              <LineMiniIcon color={TEXT_SECONDARY} />
                            </div>
                            <div style={S.zoneListStatValue}>{zone.lineCount ?? 0}</div>
                          </div>
                        </div>
                        <div style={S.zoneListPercent}>
                          {(zone.maxVehicles ?? 0) > 0 ? `${zoneUtilization}%` : '--'}
                        </div>
                      </div>
                    );
                  })}

                  {/* "Mehr anzeigen" wenn > 5 Zonen */}
                  {depotZones.length > 5 && (
                    <div
                      style={m(S.zoneListItem, S.zoneListItemLast, {
                        justifyContent: 'center',
                        cursor: 'pointer',
                        color: TEAL_LIGHT,
                      })}
                      onClick={() => setActiveTab('zones')}
                    >
                      {`+${depotZones.length - 5} ${t('DEPOT_ZONES_MoreZones', 'weitere Zonen')}`} {/* V442.31: EIN Text-Node (Cohtml-Flex-Item-Klasse) */}
                    </div>
                  )}
                </div>
              )}

              {/* ========== EMPTY STATE (wenn keine Zonen) ========== */}
              {depotZones.length === 0 && (
                <div style={S.infoText}>
                  {t('DEPOT_ZONES_NoZonesYet',
                    'Noch keine Zonen erstellt. Wechsle zum Zonen-Tab um deine erste Zone zu zeichnen.'
                  )}
                </div>
              )}
            </>
          )}

          {/* ============ ZONES TAB ============ */}
          {activeTab === 'zones' && (
            <>
              {/* V400.43: Drawing state indicator */}
              {drawingState.isDrawing ? (
                <div style={S.drawingIndicator}>
                  <div style={S.drawingHeader}>
                    <div style={S.drawingTitle}>
                      {t('DEPOT_ZONES_DrawingZone', 'Zone zeichnen')}
                    </div>
                    <CancelDrawingButton onClick={handleCancelDrawing}>
                      {t('DEPOT_ZONES_CancelDrawing', 'Abbrechen')}
                    </CancelDrawingButton>
                  </div>
                  <div style={S.drawingHint}>
                    {t('DEPOT_ZONES_DrawingHint',
                      'Klicke auf die Karte um Punkte zu setzen. Klicke auf den Startpunkt um das Polygon zu schließen. Rechtsklick = Rückgängig, ESC = Abbrechen.'
                    )}
                  </div>
                  <div style={S.drawingProgress}>
                    {`${drawingState.pointCount} / ${drawingState.maxPoints} ${t('DEPOT_ZONES_Points', 'Punkte')}`}
                    {drawingState.pointCount >= drawingState.minPoints && (
                      <span style={S.drawingCanCloseHint}>
                        {t('DEPOT_ZONES_CanClose', '(kann geschlossen werden)')}
                      </span>
                    )}
                  </div>
                </div>
              ) : (
                /* Add button — only when NOT drawing */
                <AddZoneButton onClick={handleAddZone}>
                  <span style={S.addBtnIcon}><PlusIcon /></span>
                  {t('DEPOT_ZONES_AddZone', 'Zone hinzufügen')}
                </AddZoneButton>
              )}

              {/* V401.45: Zone creation failed feedback */}
              {!drawingState.isDrawing && drawingState.creationFailed && (
                <div style={S.zcCreationFailed}>
                  {t('DEPOT_ZONES_CreationFailed', 'Zone konnte nicht erstellt werden – Überlappung mit bestehender Zone!')}
                </div>
              )}

              {depotZones.length === 0 ? (
                <div style={S.emptyState}>
                  {depotZonesEnabled
                    ? t('DEPOT_ZONES_NoZones', 'Noch keine Zonen erstellt.')
                    : t('DEPOT_ZONES_NoZonesHint', 'Aktiviere Depot Zonen und erstelle deine erste Zone.')
                  }
                </div>
              ) : (
                <div>
                  {preparedZones.map((zone) => {
                    const isExpanded = expandedZoneId === zone.id;
                    const depots = zone.depotCount ?? 0;
                    const lines = zone.lineCount ?? 0;
                    // V401.55: activityData is pre-computed in preparedZones useMemo
                    const { activityData } = zone;
                    const maxVehicles = zone.maxVehicles ?? 0;

                    return (
                      <ZoneCard
                        key={zone.id}
                        $inactive={!zone.active}
                        $expanded={isExpanded}
                      >
                        {/* Zone Card Header */}
                        <ZoneCardHeader onClick={() => handleToggleExpand(zone.id)}>
                          {/* V443.20: leerer V401.56-onClick (+stopPropagation) entfernt —
                              Klick faellt zur Karten-Expansion durch, s. ColorDot-Definition */}
                          <ColorDot $color={zone.color} />
                          <div style={S.zcInfo}>
                            <div style={S.zcName}>{zone.name}</div>
                            <div style={S.zcStatsContainer}>
                              <div style={S.zcStatItem}>
                                <DepotMiniIcon color="rgba(255,255,255,0.9)" />
                                <span style={S.zcStatNum}>{depots}</span>
                              </div>
                              <div style={S.zcStatDivider} />
                              <div style={S.zcStatItem}>
                                <LineMiniIcon color="rgba(255,255,255,0.9)" />
                                <span style={S.zcStatNum}>{lines}</span>
                              </div>
                            </div>
                          </div>
                          <div style={S.zcHeaderActions}>
                            <ExpandButton onClick={(e) => { e.stopPropagation(); handleToggleExpand(zone.id); }}>
                              {isExpanded ? '−' : '+'}
                            </ExpandButton>
                            {/* V403.2: Shape Edit Icon Button */}
                            <ShapeEditButton
                              $active={drawingState.isEditing && drawingState.editingZoneId === zone.id}
                              onClick={(e) => {
                                e.stopPropagation();
                                if (drawingState.isEditing && drawingState.editingZoneId === zone.id) {
                                  handleStopZoneShapeEdit();
                                } else {
                                  handleStartZoneShapeEdit(zone.id);
                                }
                              }}
                            >
                              {drawingState.isEditing && drawingState.editingZoneId === zone.id
                                ? <CloseEditIcon />
                                : <ShapeEditIcon color={TEXT_SECONDARY} />
                              }
                            </ShapeEditButton>
                            <MenuButton onClick={(e) => { e.stopPropagation(); handleStartEdit(zone); }}>
                              <MoreIcon color={TEXT_SECONDARY} />
                            </MenuButton>
                          </div>
                        </ZoneCardHeader>

                        {/* Expanded Details */}
                        {isExpanded && (
                          <div style={S.zcDetails}>
                            {/* Stat Boxes - 4 Spalten */}
                            <div style={S.zcStatRow}>
                              <div style={S.zcStatBox}>
                                <div style={S.zcStatNum}>{depots}</div>
                                <div style={S.zcStatLabel}>{t('DEPOT_ZONES_Depots', 'Depots')}</div>
                              </div>
                              <div style={S.zcStatBox}>
                                <div style={S.zcStatNum}>{lines}</div>
                                <div style={S.zcStatLabel}>{t('DEPOT_ZONES_Lines', 'Linien')}</div>
                              </div>
                              <div style={S.zcStatBox}>
                                <div style={S.zcStatValue}>{zone.activeVehicles ?? '--'}</div>
                                {/* V459.1.4 (DZA-4): "Unterwegs" statt "Aktiv" — die Zahl ist die Depot-Sicht (alle nicht geparkten
                                    Fahrzeuge der Zonen-Depots), nicht "Fahrzeuge meiner Linien"; "Aktiv" suggerierte Letzteres. */}
                                <div style={S.zcStatLabel}>{t('DEPOT_ZONES_VehiclesOut', 'Unterwegs')}</div>
                              </div>
                              <div style={m(S.zcStatBox, S.zcStatBoxLast)}>
                                <div style={S.zcStatValue}>{zone.maxVehicles ?? '--'}</div>
                                <div style={S.zcStatLabel}>{t('DEPOT_ZONES_Max', 'Max')}</div>
                              </div>
                            </div>

                            {/* V459.1.4 (DZA-4): Aufschluesselung der Unterwegs-Zahl — beantwortet "warum mehr als die Fahrzeuge meiner
                                Zonen-Linien?" im Spiel selbst (Summe der drei Zahlen == Unterwegs). Nur bei Fahrzeugen unterwegs. */}
                            {(zone.activeVehicles ?? 0) > 0 && zone.onLineVehicles !== undefined && (
                              <div style={S.zcBreakdown}>
                                {`${zone.onLineVehicles} ${t('DEPOT_ZONES_OnZoneLines', 'auf Zonen-Linien')} · ${zone.returningVehicles ?? 0} ${t('DEPOT_ZONES_ReturningVehicles', 'Rückkehr/Wartung')} · ${zone.otherVehicles ?? 0} ${t('DEPOT_ZONES_OtherVehicles', 'andere')}`}
                              </div>
                            )}

                            {/* V400.98: 48h Activity Chart (12 Balken × 4h) mit Grid */}
                            <div style={S.zcChartWrap}>
                              <div style={S.zcChartHeader}>
                                <div style={S.zcChartTitle}>{t('DEPOT_ZONES_Activity48h', '48h Aktivität')}</div>
                                <div style={S.zcChartLegend}>{t('DEPOT_ZONES_ChartLegend', '1 Balken = 4h')}</div>
                              </div>

                              <div style={S.zcChartContainer}>
                                {/* Y-Achse: V401.46/V401.47 — absolute Fahrzeugzahlen, '--' wenn 0 */}
                                <div style={S.zcChartYAxis}>
                                  <div style={S.zcChartYLabel}>{maxVehicles > 0 ? maxVehicles : '--'}</div>
                                  <div style={S.zcChartYLabel}>{maxVehicles > 0 ? Math.round(maxVehicles / 2) : '--'}</div>
                                  <div style={S.zcChartYLabel}>0</div>
                                </div>

                                {/* Chart Area mit Grid */}
                                <div style={S.zcChartArea}>
                                  {/* Grid Lines (100%, 50%, 0%) */}
                                  <div style={m(S.zcChartGrid, { top: 0 })} />
                                  <div style={m(S.zcChartGrid, { top: '24rem' })} />
                                  <div style={m(S.zcChartGrid, { top: '48rem' })} />

                                  {/* V401.57: Balken mit Trenner zwischen History und Live */}
                                  <div style={S.zcChartBars}>
                                    {/* History bars (12) - gedämpftere Farbe */}
                                    {activityData.map((val, i) => {
                                      const barH = maxVehicles > 0 ? (val / maxVehicles) * 48 : 2;
                                      // V401.57: History bars: 0.35 bis 0.65 opacity (gedämpfter)
                                      const opacity = activityData.length > 1
                                        ? 0.35 + (i / (activityData.length - 1)) * 0.3
                                        : 0.5;
                                      return (
                                        <div
                                          key={`h-${i}`}
                                          style={m(
                                            S.zcChartBar,
                                            {
                                              height: `${Math.max(2, barH)}rem`,
                                              background: zone.color,
                                              opacity,
                                            }
                                          )}
                                        />
                                      );
                                    })}
                                    {/* V401.57: Vertikaler Trenner */}
                                    <div style={S.zcChartSeparator} />
                                    {/* V401.57: Live bar - volle Farbkraft */}
                                    <div
                                      style={m(
                                        S.zcChartBarLive,
                                        {
                                          height: `${Math.max(2, maxVehicles > 0 ? (zone.liveValue / maxVehicles) * 48 : 2)}rem`,
                                          background: zone.color,
                                          opacity: 1,
                                        }
                                      )}
                                    />
                                  </div>
                                </div>
                              </div>

                              {/* V401.57: X-Achse mit History + Separator + Live */}
                              <div style={S.zcChartXAxis}>
                                {/* History labels (12) */}
                                {activityData.map((_, i) => {
                                  const hoursAgo = (activityData.length - i) * 4;  // V401.57: -48 bis -4
                                  const isFirst = i === 0;
                                  const isLast = i === activityData.length - 1;
                                  // Labels: -48, -36, -24, -12, -4
                                  const showLabel = isFirst || isLast || hoursAgo % 12 === 0;

                                  return (
                                    <div
                                      key={`xl-${i}`}
                                      style={S.zcChartXLabel}
                                    >
                                      {showLabel ? `-${hoursAgo}` : ''}
                                    </div>
                                  );
                                })}
                                {/* V401.57: Separator space (matches bar separator width) */}
                                <div style={S.zcChartXSeparatorSpace} />
                                {/* V401.57: Live label */}
                                <div style={S.zcChartXLabelNow}>
                                  {t('DEPOT_ZONES_ChartNow', 'jetzt')}
                                </div>
                              </div>
                            </div>

                            {/* V401.43: Settings Divider */}
                            <div style={S.zcSettingsDivider} />

                            {/* V401.43: Allow Unrestricted Lines Toggle */}
                            <div style={S.zcSettingsRow}>
                              <div style={S.zcSettingsLabel}>
                                {t('DEPOT_ZONES_AllowUnrestricted', 'Für nicht zugewiesene Linien öffnen')}
                              </div>
                              <div
                                style={m(
                                  S.zcSettingsToggle,
                                  zone.allowUnrestrictedLines ? S.zcSettingsToggleActive : {}
                                )}
                                onClick={() => handleToggleAllowUnrestricted(zone.id, zone.allowUnrestrictedLines ?? false)}
                              >
                                <div
                                  style={m(
                                    S.zcSettingsToggleKnob,
                                    zone.allowUnrestrictedLines ? S.zcSettingsToggleKnobActive : {}
                                  )}
                                />
                              </div>
                            </div>

                            {/* Action Buttons */}
                            {deleteConfirmZoneId === zone.id ? (
                              <div style={S.zcDeleteConfirm}>
                                <ConfirmDeleteButton onClick={() => handleDeleteZone(zone.id)}>
                                  {t('DEPOT_ZONES_ConfirmDeleteAction', 'Löschen')}
                                </ConfirmDeleteButton>
                                <CancelDeleteButton onClick={handleCancelDelete}>
                                  {t('DEPOT_ZONES_CancelDeleteAction', 'Abbrechen')}
                                </CancelDeleteButton>
                              </div>
                            ) : (
                              <div style={S.zcActionRow}>
                                <ZoneActionButton onClick={() => handleStartEdit(zone)}>
                                  {t('DEPOT_ZONES_Edit', 'Bearbeiten')}
                                </ZoneActionButton>
                                <ZoneActionButton $last onClick={() => handleRequestDelete(zone.id)}>
                                  {t('DEPOT_ZONES_Delete', 'Löschen')}
                                </ZoneActionButton>
                              </div>
                            )}
                          </div>
                        )}

                        {/* V400.85: Inline Edit Panel (preserved from V400.85) */}
                        {editingZoneId === zone.id && (
                          <div style={S.editPanel}>
                            {/* Name Input */}
                            <div style={S.editSection}>
                              <div style={S.editLabel}>{t('DEPOT_ZONES_EditName', 'Name')}</div>
                              <input
                                ref={editInputRef}
                                type="text"
                                style={S.editInput}
                                value={editName}
                                onChange={(e) => setEditName(Array.from(e.target.value).slice(0, 32).join(''))} // V443.43: codepoint-safe
                              />
                            </div>

                            {/* Color Picker - V400.99: editSectionLast für kein unteres Margin */}
                            <div style={m(S.editSection, S.editSectionLast)}>
                              <div style={S.editLabel}>{t('DEPOT_ZONES_EditColor', 'Farbe')}</div>
                              <div style={S.colorSwatchRow}>
                                {ZONE_PRESET_COLORS.map((color) => (
                                  <div
                                    key={color.index}
                                    style={m(
                                      S.colorSwatch,
                                      { background: color.hex },
                                      editColorIndex === color.index ? S.colorSwatchSelected : {}
                                    )}
                                    onClick={() => handleSelectColor(color.index)}
                                    title={t(color.nameKey)}
                                  >
                                    {/* V400.85: Inner dot statt Unicode Checkmark (sicherer in Cohtml) */}
                                    {editColorIndex === color.index && (
                                      <div style={S.colorSwatchInner} />
                                    )}
                                  </div>
                                ))}
                              </div>
                            </div>

                            {/* Action Buttons */}
                            <div style={S.editActions}>
                              <SaveButton onClick={handleSaveEdit}>
                                {t('DEPOT_ZONES_Save', 'Speichern')}
                              </SaveButton>
                              <CancelEditButton onClick={handleCancelEdit}>
                                {/* V400.85: Reuse existing key statt neuen */}
                                {t('DEPOT_ZONES_CancelDeleteAction', 'Abbrechen')}
                              </CancelEditButton>
                            </div>
                          </div>
                        )}
                      </ZoneCard>
                    );
                  })}
                </div>
              )}
            </>
          )}

          {/* ============ ASSIGN TAB ============ */}
          {activeTab === 'assign' && (
            <>
              {/* V400.103: Linie Header - NUR wenn Linie ausgewählt (jetzt OBEN) */}
              {selectedLineId && (
                <div style={S.assignLineCard}>
                  <div style={S.assignLineIconBox}>
                    {getTransportIcon(selectedLineType)}
                  </div>
                  <div style={S.assignLineInfo}>
                    <div style={S.assignLineLabel}>{t('DEPOT_ZONES_Line', 'Linie')}</div>
                    <div style={S.assignLineName}>
                      {selectedLineName || `#${selectedLineId}`}
                    </div>
                  </div>
                </div>
              )}

              {/* V418.63: Feature Toggle moved to Overview tab */}

              {/* V400.103: Rest - conditional auf selectedLineId */}
              {selectedLineId ? (
                <>
                  {/* "Keine Zone" Option */}
                  <ZoneOption
                    $selected={selectedZoneId === 0}
                    onClick={handleSelectNoZone}
                  >
                    <div style={selectedZoneId === 0 ? m(S.checkboxOuter, { border: `2rem solid ${TEAL_LIGHT}` }) : S.checkboxOuter}>
                      {selectedZoneId === 0 && <div style={S.checkboxInner} />}
                    </div>
                    <div style={m(S.assignZoneColorDot, { background: 'rgba(255, 255, 255, 0.3)' })} />
                    <div style={S.zoneBody}>
                      <div style={S.zoneName}>
                        {t('DEPOT_ZONES_NoZoneOption', 'Keine Zone')}
                        {(currentLineZoneId === 0 || currentLineZoneId === null) && (
                          <div style={S.assignCurrentIcon}>
                            <CurrentAssignmentIcon />
                          </div>
                        )}
                      </div>
                      <div style={S.assignZoneDetail}>
                        {t('DEPOT_ZONES_NoZoneDesc', 'Standard-Zuweisung')}
                      </div>
                    </div>
                  </ZoneOption>

                  {/* Divider */}
                  <div style={m(S.divider, { margin: '12rem 0' })} />

                  {/* Zone selection label */}
                  <div style={S.sectionLabel}>{t('DEPOT_ZONES_SelectZone', 'Zone auswählen')}</div>

                  {/* Hint when no zones exist */}
                  {depotZones.length === 0 && (
                    <div style={S.infoHint}>
                      {t('DEPOT_ZONES_NoZonesForAssign', 'Erstelle zuerst eine Zone im "Zonen"-Tab.')}
                    </div>
                  )}

                  {/* Zone list */}
                  <div>
                    {depotZones.map((zone: DepotZone) => {
                      const isSelected = selectedZoneId === zone.id;
                      const isCurrent = currentLineZoneId !== null && zone.id === currentLineZoneId;
                      return (
                        <ZoneOption
                          key={zone.id}
                          $selected={isSelected}
                          onClick={() => handleSelectZone(zone.id)}
                        >
                          <div style={isSelected ? m(S.checkboxOuter, { border: `2rem solid ${TEAL_LIGHT}` }) : S.checkboxOuter}>
                            {isSelected && <div style={S.checkboxInner} />}
                          </div>
                          <div style={m(S.assignZoneColorDot, { background: zone.color })} />
                          <div style={S.zoneBody}>
                            <div style={S.zoneName}>
                              {zone.name}
                              {isCurrent && (
                                <div style={S.assignCurrentIcon}>
                                  <CurrentAssignmentIcon />
                                </div>
                              )}
                            </div>
                            <div style={m(S.zcStatsContainer, { marginTop: '0rem' })}>
                              <div style={S.zcStatItem}>
                                <DepotMiniIcon color="rgba(255,255,255,0.8)" />
                                <span style={S.zcStatNum}>{zone.depotCount ?? 0}</span>
                              </div>
                              <div style={S.zcStatDivider} />
                              <div style={S.zcStatItem}>
                                <LineMiniIcon color="rgba(255,255,255,0.8)" />
                                <span style={S.zcStatNum}>{zone.lineCount ?? 0}</span>
                              </div>
                            </div>
                          </div>
                        </ZoneOption>
                      );
                    })}
                  </div>

                  {/* Submit button — V443.20: styled-component mit Hover (Zustands-Optik unveraendert) */}
                  <AssignSubmitButton
                    $disabled={selectedZoneId === null}
                    $busy={isAssigning}
                    onClick={selectedZoneId !== null && !isAssigning ? handleAssignZone : undefined}
                  >
                    {isAssigning
                      ? t('DEPOT_ZONES_Assigning', 'Wird zugewiesen...')
                      : t('DEPOT_ZONES_AssignAction', 'Zuweisen')
                    }
                  </AssignSubmitButton>
                </>
              ) : (
                <div style={S.emptyState}>
                  {t('DEPOT_ZONES_SelectLineFirst',
                    'Wähle zuerst eine Linie in der Verkehrsleitzentrale aus und klicke dort auf "Depot Zonen".'
                  )}
                </div>
              )}
            </>
          )}

        </div>
      </div>
    </div>
  );
}
