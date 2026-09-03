/**
 * Flow Rivers Panel - V427.7, Redesign V441.7
 *
 * Zeigt Fluss-Linien-Overlay-Einstellungen (Geschwindigkeit/Volumen/Laerm-Abgase/Durchgang je Strasse).
 * Muster uebernommen von transit-operations/index.tsx (Panel-Rahmen/Header/Mount-Trigger)
 * und custom-phase-tool/main-panel/GreenWavePanel.tsx (SettingRow/SyncCheckbox/Slider-Drag).
 * V427.4: dritter Farbmodus (Laerm/Abgase), Tageszeit-Slider (0..96 Viertelstunden),
 * Gruene-Welle-Korridor-Toggle, Vergleich-Sektion (Snapshot + Ghost-Overlay).
 * V427.7: vierter Farbmodus (Durchgangsverkehr), Ziel-Hotspots-Toggle, Fluss-Spur-Sektion.
 * V441.7 (Jens: "Menue visuell optimieren"): INFO-HOVER-BANNER unter dem Header (bestaetigtes
 * Pattern aus GreenWavePanel:1444 hoveredInfo/handleInfoHover — die 4 statischen Hinweis-Bloecke
 * wandern in Hover-Beschreibungen, inkl. der V441.5-Audit-Tooltips ProblemsOnly + Laerm-Relativ);
 * Farbmodus als DROPDOWN (COHTML-sichere Mechanik aus common/dropdown.tsx V255: click-outside,
 * statische Style-Objekte, Unicode-Pfeile — TTE-gruen gestylt) statt 2x2-Button-Grid; FILTER als
 * EINE Gruppen-Karte mit 1rem-Trennern statt 5 loser Bloecke; Tageszeit als EIN Block mit
 * "Jetzt"-Chip in der Kopfzeile; LEGENDE als zusammenhaengender Farbbalken direkt beim Modus.
 * Alle Trigger-/State-/Slider-Logik unveraendert uebernommen (nur Layout/Praesentation neu).
 * V442.2 (Zessons: "Header nach Info-Header-Konvention, Flackern beheben"): Header exakt auf
 * das GreenWavePanel-Muster gezogen (IconBox 32rem mit neuem FlowRiversIcon — drei Sankey-
 * Wellen in den echten Rampenfarben — + flex-shrink: 0); INFO-BANNER von min-height 34 auf
 * FESTE 52rem-GWP-Hoehe mit Info-Icon und 12rem-Text (die wachsende min-height war Zessons'
 * Flacker-Ursache); PanelContainer expliziter Column-Flex; Banner-Hover-Texte auf zwei
 * Zeilen kuratiert (die alten Doppel-Konkatenationen liefen dreizeilig).
 * V442.4 (Zessons Testrunde 2, UI-Punkte [3]+[6]+[8]): Header-IconBox auf die HAUPT-Panel-
 * Konvention (36rem/12rem, main-panel/header.tsx + function-selection); Master-Toggle als
 * Feature-Karte mit Slider-Switch (Depot-Zonen-Muster, TTE-gruen) + An/Aus-Badge; die
 * Checkbox-Listen ERSETZT durch ToggleTile-Kacheln mit eigenen SVG-Icons
 * (function-selection-Muster: IconBox links, Label rechts, Checkmark als zweites Aktiv-
 * Signal); Schriftgroesse der Kachel-Labels dynamisch nach Label-Laenge (tileFont — Cohtml
 * kennt kein Auto-Fit); Wording-Runde: kuerzere, natuerlichere Labels (de-DE/en-US synchron).
 * V442.7 (Zessons Testrunde 4, Punkt [7]): Sektionen "Vergleich" (Momentaufnahme + Ghost)
 * und "Fluss-Spur" ERSATZLOS entfernt — als unsinnig erkannter Ballast. Backend-Gegenstuecke
 * (SnapshotFlowJob/Ghost-Pfade/FlowTraceSystem) sind in derselben Runde zurueckgebaut.
 * V442.11 (Zessons [6]): Tageszeit als ZUSTANDS-Block — Modus-Badge (Live gruen /
 * Rueckschau amber) statt frei schwebendem "Jetzt"-Chip, Uhrzeit nur in der Rueckschau,
 * "Zurueck zu Live"-Button existiert NUR im Rueckschau-Modus (Anwesenheit = zweiter
 * Zustands-Indikator), Zeit-Marker in der V441.23b-Drei-Zellen-Konstruktion.
 * V442.30 (Zessons Testrunde 13, [3]+[4]): ZIEL-HOTSPOT-KACHEL kommuniziert ihren Zustand —
 * Badge "sammelt Daten…" / "Gebiete: n" / "keine Haeufung" (Backend hotspotState/hotspotCount,
 * event-getrieben gepusht) + Erklaerzeile unter der aktiven Kachel (Wolke/Kern/Ausbuchtung,
 * Live-Daten). Loca-Audit: fuenf Banner-Texte auf die zwei 52rem-Zeilen gekuerzt, Fallbacks
 * auf den de-DE-Stand gezogen, tote Keys FR_InertiaHint/FR_LegendWidth entfernt.
 * V442.31 (Zessons-Wunsch, Testrunde 14 bestanden): SLIDER "Anzahl Gebiete" 1..hotspotLimitMax
 * (Backend MAX_HOTSPOTS 24->32) als LimitCard unter der aktiven Kachel — Drag-Mechanik des
 * Tageszeit-Sliders (lokaler Wert, EIN Trigger on-release, kein Trigger ohne Track), Badge
 * "Gebiete: n+" wenn das Backend mehr signifikante Gebiete akzeptiert als gezeichnet (hotspotCapped);
 * Kachel AN setzt den Slider backendseitig auf das Maximum zurueck (Session-State, kein Save).
 */

import { useContext, useCallback, useEffect, useMemo, useRef, useState, CSSProperties } from 'react';
import styled from 'styled-components';
import { bindValue, useValue, trigger } from 'cs2/api';

import { LocaleContext } from '@/context';
import { getString } from '@/localisations';
import Info from '@/components/common/icons/info'; // V442.2: Info-Banner-Icon (GWP-Konvention)

// =============================================================================
// FARB-KONSTANTEN (aus GreenWavePanel/transit-operations uebernommen)
// =============================================================================

const WERDER_GREEN_LIGHT = 'rgba(50, 180, 110, 1)';
const TEXT_PRIMARY = 'rgba(255, 255, 255, 0.9)';
const TEXT_SECONDARY = 'rgba(255, 255, 255, 0.7)';
const BORDER = 'rgba(255, 255, 255, 0.08)';

// Flow-Status-Farben fuer die Legende — MUESSEN den Backend-Farben entsprechen
// (FlowRiversSystem.AggregateJob.cs GradientColor, V427.9: ColorBrewer-RdYlGn-5-Stopp-Rampe + Okabe-Ito-Colorblind)
// V441.17 (Jens-Befund "Differenz wenig->mittel faellt auf", am Code verifiziert): Die Legende
// bildete die Rampe FALSCH ab — sie zeigte 4 Stufen, davon eine ERFUNDENE Farbe (#D7191C kommt
// in GradientColor nicht vor), und liess die Stopps c3/c1 ganz weg. Dadurch stand Gruen optisch
// direkt neben Gelb, waehrend im Bild Hellgruen dazwischenliegt — genau der gemeldete Eindruck.
// Jetzt: alle 5 echten Stopps, Namen nach ihrer Rampen-Position (c4..c0) statt nach Bedeutung.
// V441.23 (Jens-Befund "Farben zu plain, nicht TTE-artig"): Die Rampe ist nicht mehr ColorBrewer
// RdYlGn pur, sondern die TTE-eigene Fluss-Achse Petrol-Jade -> Blattgruen -> Sandgold ->
// Koralle -> Karmin. Herleitung, Kontrast-Rechnung und die Selbstkorrektur zum verworfenen
// Milch-Mix stehen im Backend bei GradientColor — DIESE FUENF WERTE MUESSEN DORT IDENTISCH
// SEIN (V441.17-Lehre: eine erfundene Legendenfarbe kostete bereits eine Testrunde).
const FLOW_C4 = 'rgba(5, 133, 97, 0.9)';        // #058561 Petrol-Jade        (goodness 1.00)
const FLOW_C3 = 'rgba(117, 199, 112, 0.9)';     // #75C770 Blattgruen         (goodness 0.75)
const FLOW_C2 = 'rgba(247, 204, 140, 0.9)';     // #F7CC8C Sandbeige          (goodness 0.50)
const FLOW_C1 = 'rgba(247, 112, 87, 0.9)';      // #F77057 Koralle            (goodness 0.25)
const FLOW_C0 = 'rgba(140, 10, 51, 0.9)';       // #8C0A33 Karmin             (goodness 0.00)
const FLOW_C4_CB = 'rgba(0, 114, 178, 0.9)';    // #0072B2 Blau (Okabe-Ito)
const FLOW_C3_CB = 'rgba(87, 181, 232, 0.9)';   // #56B4E9 Himmelblau
const FLOW_C2_CB = 'rgba(240, 228, 66, 0.9)';   // #F0E442 Gelb
const FLOW_C1_CB = 'rgba(230, 159, 0, 0.9)';    // #E69F00 Orange
const FLOW_C0_CB = 'rgba(140, 61, 0, 0.9)';     // dunkles Vermillion
// V441.37 (Jens: "7 waeren angebracht, vielleicht sogar 9"): die vier ZWISCHEN-Stopps. Sie liegen
// BEWUSST nicht auf der linearen Mitte ihrer Nachbarn — dort waeren sie wirkungslos, weil eine
// piecewise-lineare Rampe durch den Mittelpunkt dieselbe Gerade ist. Gesaettigter gewaehlt, weil
// RGB-Interpolation zur Mitte hin ausgraut; s1 (Ziegel) ist zusaetzlich heller als die Mitte und
// entschaerft damit den bisher haertesten Sprung Koralle->Karmin ("Dramatik rausnehmen bei
// belastet-aber-nicht-ueberlastet"). MUESSEN identisch zu GradientColor im Backend sein.
const FLOW_S7 = 'rgba(46, 154, 104, 0.9)';      // #2E9A68 Jade               (goodness 0.875)
const FLOW_S5 = 'rgba(184, 206, 114, 0.9)';     // #B8CE72 Lind               (goodness 0.625)
const FLOW_S3 = 'rgba(245, 168, 112, 0.9)';     // #F5A870 Apricot            (goodness 0.375)
const FLOW_S1 = 'rgba(214, 62, 74, 0.9)';       // #D63E4A Ziegel             (goodness 0.125)
const FLOW_S7_CB = 'rgba(43, 147, 206, 0.9)';   // #2B93CE
const FLOW_S5_CB = 'rgba(165, 204, 145, 0.9)';  // #A5CC91
const FLOW_S3_CB = 'rgba(237, 193, 33, 0.9)';   // #EDC121
const FLOW_S1_CB = 'rgba(179, 110, 0, 0.9)';    // #B36E00
// V427.19: neutrales Grau fuer "Daten laufen ein" — Pendant zum Backend NEUTRAL_DATA_COLOR
const FLOW_NEUTRAL = 'rgba(158, 158, 158, 0.9)'; // #9E9E9E
// V427.7: violette Ziel-Hotspot-Farbe
const HOTSPOT_COLOR = 'rgba(204, 77, 242, 0.9)';

// =============================================================================
// TYPES
// =============================================================================

interface FlowRiversState {
  enabled: boolean;
  colorMode: number;   // 0=Geschwindigkeit, 1=Volumen, 2=Laerm/Abgase, 3=Durchgang (V427.7)
  timeMode: number;    // 0=Jetzt, 1-4=Buckets (Alt-API), 5=Slider (timeQuarter)
  timeQuarter: number; // 0..96 Viertelstunden (V427.4: Tageszeit-Slider)
  problemsOnly: boolean;
  hideEmpty: boolean;
  colorblind: boolean;
  showGreenWave: boolean; // V427.4: Gruene-Welle-Korridore markieren
  showHotspots: boolean;  // V427.7: Ziel-Hotspots (Wolken ueber den Zielgebieten) anzeigen
  // V442.30 (Zessons [4]): Zustand der Ziel-Hotspots — 0 aus, 1 sammelt Daten (Kaltstart/Pause),
  // 2 live (hotspotCount Wolken), 3 Grid voll, aber keine Haeufung. Event-getrieben vom Backend
  // (FlowRiversSystem.PushHotspotStateIfChanged), damit "warum sehe ich nichts?" eine Antwort hat.
  hotspotState: number;
  // V442.34: GW-Kachelzustand (0 aus, 1 rechnet, 2 Korridore im Ausschnitt, 3 keine) — Erklaerzeile
  // unter der Kachel, wenn die Option sichtbar "nichts tut" (Sync-Gruppen fehlen oder liegen ausserhalb).
  greenWaveState: number;
  hotspotCount: number;
  // V442.31: Slider "Anzahl Gebiete" — hotspotLimit 1..hotspotLimitMax (Backend MAX_HOTSPOTS, eine
  // Quelle); hotspotCapped = es gibt mehr signifikante Gebiete als gezeichnet werden (Badge "n+").
  hotspotLimit: number;
  hotspotLimitMax: number;
  hotspotCapped: boolean;
}

const defaultFlowRiversState: FlowRiversState = {
  enabled: false,
  colorMode: 0,
  timeMode: 0,
  timeQuarter: 48,
  problemsOnly: false,
  hideEmpty: false,
  colorblind: false,
  showGreenWave: false,
  showHotspots: false,
  hotspotState: 0,
  greenWaveState: 0,
  hotspotCount: 0,
  hotspotLimit: 32,
  hotspotLimitMax: 32,
  hotspotCapped: false,
};

// =============================================================================
// BINDINGS (Modul-Ebene, wie transit-operations es macht)
// =============================================================================

const flowRiversState$ = bindValue<string>('C2VM.TLE', 'tle.flowRiversState', '{}');

// =============================================================================
// STYLED COMPONENTS (Panel-Rahmen/Header wie transit-operations PanelContainer/PanelHeader)
// =============================================================================

const PanelContainer = styled.div`
  width: 400rem; /* V427.6: 320 war gequetscht (Zessons-Ingame-Feedback) */
  display: flex; /* V442.2: expliziter Column-Flex (CS2-Konvention) — erst damit greifen die flex-shrink-Wachen von Header/Banner */
  flex-direction: column;
  background-color: var(--ttePanelBg);
  backdrop-filter: var(--ttePanelBlur);
  border-radius: 0;
  box-shadow: 0 8rem 32rem rgba(0, 0, 0, 0.6), 0 0 1rem rgba(255, 255, 255, 0.05);
  border: 1rem solid rgba(255, 255, 255, 0.1);
  color: var(--textColor);
  font-size: 14rem;
`;

// V442.2 (Zessons "Header nach Info-Header-Konvention, feste Hoehen gegen Flackern"):
// exakt das GreenWavePanel-Muster (S.header/S.headerLeft/S.headerIcon, GreenWavePanel.tsx
// ~358-389): IconBox 32rem mit Feature-Icon + flex-shrink: 0 — der alte Header war der
// nackte transit-operations-Rahmen ohne IconBox und ohne Shrink-Schutz.
const PanelHeader = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 12rem 16rem;
  border-bottom: 1rem solid ${BORDER};
  background: rgba(0, 0, 0, 0.15);
  flex-shrink: 0;
`;

const HeaderLeft = styled.div`
  display: flex;
  align-items: center;
  flex: 1 1 0%;
  min-width: 0;
`;

// V442.4 (Zessons Testrunde 2: "Info-Header so gross wie bei den anderen"): 32->36rem +
// marginRight 12rem — exakt die HAUPT-Panel-Konvention (main-panel/header.tsx +
// function-selection, beide 36rem/12rem; die 32rem stammten aus dem kompakteren GWP).
const HeaderIconBox = styled.div`
  width: 36rem;
  height: 36rem;
  display: flex;
  align-items: center;
  justify-content: center;
  background: rgba(0, 0, 0, 0.25);
  margin-right: 12rem;
  flex-shrink: 0;
`;

// V442.2: Feature-Icon "Fluss-Baender" — drei Sankey-Strom-Wellen in den echten
// TTE-Rampenfarben (Petrol-Jade/Apricot/Koralle, identisch zur Legende unten),
// Dicken gestaffelt wie die Verkehrsmenge im Feature selbst.
// V442.4: 22->26px, passend zur 36rem-Box (gleiche Fuellquote wie das TTE-Radar-Logo).
const FlowRiversIcon = () => (
  <svg width="26" height="26" viewBox="0 0 24 24" fill="none">
    <path d="M2 6.5 C 7 3.5, 12 9, 17 6.5 S 22 4.5, 22 4.5" stroke="rgba(5, 133, 97, 1)" strokeWidth="3.2" strokeLinecap="round"/>
    <path d="M2 12.5 C 7 10, 12 15, 17 12.5 S 22 10.5, 22 10.5" stroke="rgba(245, 168, 112, 1)" strokeWidth="2.4" strokeLinecap="round"/>
    <path d="M2 18.5 C 7 16.5, 12 21, 17 18.5 S 22 17, 22 17" stroke="rgba(247, 112, 87, 1)" strokeWidth="1.7" strokeLinecap="round"/>
  </svg>
);

const PanelTitle = styled.div`
  font-size: 13rem;
  font-weight: 700;
  color: ${WERDER_GREEN_LIGHT};
  letter-spacing: 0.5rem;
  text-transform: uppercase;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
`;

// V413.28-Muster (transit-operations CloseBtn): SVG-Close-Icon statt Text
const CloseBtn = styled.div`
  width: 28rem;
  height: 28rem;
  display: flex;
  align-items: center;
  justify-content: center;
  border-radius: 0;
  cursor: pointer;
  background: transparent;
  border: 1rem solid rgba(255, 255, 255, 0.08);
  transition: background 0.15s, border-color 0.15s;
  &:hover {
    background: rgba(239, 68, 68, 0.25);
    border: 1rem solid rgba(239, 68, 68, 0.4);
  }
`;

const CloseIcon = () => (
  <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="rgba(255, 255, 255, 0.7)" strokeWidth="1.5">
    <path d="M1 1l8 8M9 1l-8 8" />
  </svg>
);

// V442.2 (FLACKER-FIX, Zessons-Befund "keine feste Hoehe"): Das Banner hatte nur
// min-height 34rem — jeder Hover-Wechsel auf einen zweizeiligen Text liess es wachsen
// und das GANZE Panel springen. Jetzt exakt die GreenWavePanel-Konvention
// (S.infoBanner, GWP ~400-423): FESTE 52rem + flex-shrink: 0 + Info-Icon + 12rem-Text
// im gruenen TTE-Ton. overflow: hidden ist die Wache gegen Ausreisser-Texte —
// die Hover-Texte sind auf zwei Zeilen kuratiert (s. legendInfo/timeInfo).
const InfoBanner = styled.div`
  height: 52rem;
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 8rem 12rem;
  border-bottom: 1rem solid rgba(50, 180, 110, 0.2);
  background: rgba(50, 180, 110, 0.08);
  flex-shrink: 0;
  overflow: hidden;
`;

const InfoBannerIconBox = styled.div`
  width: 20rem;
  height: 20rem;
  margin-right: 10rem;
  opacity: 0.7;
  flex-shrink: 0;
  display: flex;
  align-items: center;
  justify-content: center;
`;

const InfoBannerText = styled.div`
  font-size: 12rem;
  line-height: 1.3;
  color: rgba(255, 255, 255, 0.85);
  flex: 1 1 0%;
  min-width: 0;
`;

const Content = styled.div`
  padding: 14rem 16rem 16rem 16rem;
  display: flex;
  flex-direction: column;
`;

const Section = styled.div`
  margin-bottom: 14rem;
`;

const SectionTitle = styled.div`
  font-size: 10rem;
  font-weight: 600;
  color: ${WERDER_GREEN_LIGHT};
  text-transform: uppercase;
  letter-spacing: 0.6rem;
  margin-bottom: 6rem;
`;

// V442.4: GroupCard/GroupDivider/GroupRow (V441.7-Checkbox-Listen) ENTFERNT —
// die Filter/Vergleich-Zeilen sind jetzt ToggleTile-Kacheln (s. oben).
const SettingLabel = styled.div`
  flex: 1 1 0%;
  font-size: 12rem;
  color: ${TEXT_PRIMARY};
`;

// V442.4: SyncCheckbox (Kasten) entfernt — der Checkmark allein dient den Kacheln
// als zweites Aktiv-Signal neben der Farbe.
const SyncCheckmark = () => (
  <svg width="12" height="12" viewBox="0 0 24 24" fill={WERDER_GREEN_LIGHT}>
    <path d="M9 16.17L4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41L9 16.17z" />
  </svg>
);

// =============================================================================
// V442.4 (Zessons Testrunde 2, Punkte [3]+[6]): MASTER-FEATURE-KARTE mit Slider-
// Toggle (Vorbild Depot-Zonen FeatureCard/featureToggle, dort TEAL — hier in den
// TTE-Werder-Gruen-Konventionen) + TOGGLE-KACHELN mit SVG-Icons (Vorbild
// function-selection FunctionButton: Icon-Box links, Text rechts) als Abloesung
// der Checkbox-Listenzeilen.
// =============================================================================

const MasterCard = styled.div<{ $active: boolean }>`
  display: flex;
  flex-direction: column;
  padding: 12rem 14rem;
  background: ${p => p.$active ? 'rgba(50, 180, 110, 0.12)' : 'rgba(0, 0, 0, 0.2)'};
  border: 1rem solid ${p => p.$active ? 'rgba(50, 180, 110, 0.3)' : BORDER};
  margin-bottom: 14rem;
  cursor: pointer;
  transition: background 0.15s, border-color 0.15s;
  &:hover {
    background: ${p => p.$active ? 'rgba(50, 180, 110, 0.18)' : 'rgba(255, 255, 255, 0.04)'};
  }
`;

const MasterRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
`;

// Slider-Toggle (Depot-Zonen-Masse: Track 44x24, Knob 18, Slide 3->23)
const MasterToggleTrack = styled.div<{ $active: boolean }>`
  width: 44rem;
  height: 24rem;
  position: relative;
  flex-shrink: 0;
  margin-right: 12rem;
  background: ${p => p.$active ? 'rgba(30, 144, 83, 1)' : 'rgba(255, 255, 255, 0.12)'};
  transition: background 0.2s;
`;

const MasterToggleKnob = styled.div<{ $active: boolean }>`
  position: absolute;
  top: 3rem;
  left: ${p => p.$active ? '23rem' : '3rem'};
  width: 18rem;
  height: 18rem;
  background: ${p => p.$active ? 'white' : 'rgba(255, 255, 255, 0.9)'};
  transition: left 0.2s, background 0.2s;
`;

const MasterInfo = styled.div`
  flex: 1 1 0%;
  min-width: 0;
`;

const MasterTitle = styled.div<{ $active: boolean }>`
  font-size: 12.5rem;
  font-weight: 600;
  margin-bottom: 3rem;
  color: ${p => p.$active ? 'rgba(120, 230, 170, 1)' : TEXT_PRIMARY};
`;

const MasterDesc = styled.div`
  font-size: 10rem;
  color: ${TEXT_SECONDARY};
  line-height: 1.35;
`;

const MasterBadge = styled.div<{ $active: boolean }>`
  font-size: 9rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  padding: 4rem 8rem;
  margin-left: 12rem;
  flex-shrink: 0;
  color: ${p => p.$active ? 'rgba(120, 230, 170, 1)' : TEXT_SECONDARY};
  background: ${p => p.$active ? 'rgba(50, 180, 110, 0.15)' : 'rgba(255, 255, 255, 0.06)'};
`;

// Toggle-Kachel: Icon-Box links (28rem — kleinere Schwester der 36rem-Funktionsauswahl,
// 5 Kacheln im 400rem-Panel), Label flex, Checkmark rechts nur im Aktiv-Zustand
// (zweites Signal neben der Farbe — Farbenblind-Robustheit).
const ToggleTile = styled.div<{ $active: boolean }>`
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 7rem 10rem;
  margin-bottom: 6rem;
  cursor: pointer;
  background: ${p => p.$active ? 'rgba(50, 180, 110, 0.16)' : 'rgba(0, 0, 0, 0.15)'};
  border: 1rem solid ${p => p.$active ? 'rgba(50, 180, 110, 0.45)' : BORDER};
  &:hover {
    background: ${p => p.$active ? 'rgba(50, 180, 110, 0.22)' : 'rgba(255, 255, 255, 0.05)'};
  }
`;

const TileIconBox = styled.div`
  width: 28rem;
  height: 28rem;
  display: flex;
  align-items: center;
  justify-content: center;
  background: rgba(0, 0, 0, 0.25);
  margin-right: 10rem;
  flex-shrink: 0;
`;

const TileLabel = styled.div<{ $active: boolean }>`
  flex: 1 1 0%;
  min-width: 0;
  font-weight: 500;
  color: ${p => p.$active ? 'rgba(220, 255, 235, 0.95)' : TEXT_PRIMARY};
`;

// V442.4: dynamische Schriftgroesse nach Label-Laenge (Zessons: "Schrift muss sich
// dynamisch anpassen") — Cohtml kennt kein Auto-Fit, deshalb Stufen + Zwei-Zeilen-
// Erlaubnis (kein nowrap). Schwellen fuer die ~120rem Textbreite der Kacheln kalibriert.
const tileFont = (label: string): CSSProperties =>
  label.length > 26
    ? { fontSize: '10.5rem', lineHeight: 1.15 }
    : label.length > 18
      ? { fontSize: '11.5rem', lineHeight: 1.2 }
      : { fontSize: '12.5rem', lineHeight: 1.2 };

// V442.30 (Zessons [4], USER-KOMMUNIKATION): Zustands-Badge in der Ziel-Hotspot-Kachel —
// dieselbe Formensprache wie ModeBadge/MasterBadge (9rem, uppercase, flaches Feld), drei
// Toene: AMBER "sammelt Daten" (Kaltstart/Pause — das Sampling friert bei Pause ein),
// GRUEN "n Gebiete" (live), GRAU "keine Haeufung" (Grid voll, aber kein Cluster signifikant —
// eine gleichverteilte Stadt hat ehrlich keinen Hotspot). Beantwortet "warum sehe ich
// nichts?" direkt am Schalter statt in einem Hover-Text.
const TileBadge = styled.div<{ $tone: 'warm' | 'live' | 'none' }>`
  font-size: 9rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.4rem;
  padding: 3rem 7rem;
  margin-left: 8rem;
  margin-right: 6rem;
  flex-shrink: 0;
  white-space: nowrap;
  color: ${p => p.$tone === 'live' ? 'rgba(120, 230, 170, 1)' : p.$tone === 'warm' ? 'rgba(240, 190, 90, 1)' : TEXT_SECONDARY};
  background: ${p => p.$tone === 'live' ? 'rgba(50, 180, 110, 0.15)' : p.$tone === 'warm' ? 'rgba(240, 190, 90, 0.12)' : 'rgba(255, 255, 255, 0.06)'};
  border: 1rem solid ${p => p.$tone === 'live' ? 'rgba(50, 180, 110, 0.4)' : p.$tone === 'warm' ? 'rgba(240, 190, 90, 0.35)' : BORDER};
`;

// V442.30 (Zessons [4]): Erklaerzeile unter der AKTIVEN Ziel-Hotspot-Kachel — was die Wolke
// zeigt (Rand/Kern/Ausbuchtung) und woher die Daten kommen (Live, letzte Spielminuten).
// Statisch sichtbar, solange die Kachel an ist (der Hover-Banner verlangt eine Aktion; die
// Zeile hier erklaert das Bild, waehrend man es ansieht). MasterDesc-Masse (10rem, 1.35).
// V442.31: Slider-Karte "Anzahl Gebiete" unter der Hotspot-Kachel (SliderContainer-Optik, kompakter)
const LimitCard = styled.div`
  padding: 10rem 12rem 12rem 12rem;
  background: rgba(0, 0, 0, 0.15);
  border: 1rem solid ${BORDER};
  margin-bottom: 6rem;
  flex-shrink: 0;
`;

// V442.31-Fix (Zessons-Screenshot: "32 / 32" stand in DREI Zeilen): Ursache ist NICHT Zeilenumbruch,
// sondern der CS2/Cohtml-Default display:flex + flex-direction:column — mehrere JSX-Kinder
// ({a} / {b} = drei Text-Nodes) werden je ein anonymes Flex-Item = je eine Zeile. Robuster Fix
// (gilt projektweit, s. Depot-Zones-Zeichenmodus): EIN Text-Node (Template-String) UND der
// Container explizit als Row. white-space/inline helfen hier NICHT (die alten Depot-Versuche).
const LimitValue = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  white-space: nowrap;
  flex-shrink: 0;
`;

// V442.31-Polish (Zessons: "slightly eleganter"): Wert dominant, Maximum leise — "32" gruen/fett
// wie die Uhrzeit des Zeit-Sliders (SliderValue 14rem/700), "/ 32" sekundaer und kleiner. Zwei
// ELEMENTE (keine Text-Nodes) in der Row — die Cohtml-Flex-Item-Klasse greift nicht.
const LimitValueMain = styled.div`
  font-size: 14rem;
  font-weight: 700;
  color: ${WERDER_GREEN_LIGHT};
  white-space: nowrap;
`;

const LimitValueMax = styled.div`
  font-size: 10rem;
  font-weight: 500;
  color: ${TEXT_SECONDARY};
  margin-left: 4rem;
  white-space: nowrap;
`;

const TileHint = styled.div`
  font-size: 10rem;
  line-height: 1.35;
  color: ${TEXT_SECONDARY};
  padding: 0 4rem 0 4rem;
  margin-top: 2rem;
`;

// =============================================================================
// V442.4: KACHEL-ICONS — simple Stroke-Shapes (Cohtml-sicher, keine Dasharrays/
// Filter), Farbe als Prop: gedaempft im Aus-Zustand, semantische Farbe im An-Zustand.
// =============================================================================

const ICON_DIM = 'rgba(255, 255, 255, 0.55)';

// Nur Problemstellen: Warndreieck
const IconWarn = ({ c }: { c: string }) => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <path d="M12 3 L22 20 L2 20 Z" stroke={c} strokeWidth="2" strokeLinejoin="round"/>
    <line x1="12" y1="10" x2="12" y2="14.5" stroke={c} strokeWidth="2" strokeLinecap="round"/>
    <circle cx="12" cy="17.2" r="1.3" fill={c}/>
  </svg>
);

// Leere Strassen ausblenden: durchgestrichenes Auge
const IconEyeOff = ({ c }: { c: string }) => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <path d="M3 12 C 6 7, 18 7, 21 12 C 18 17, 6 17, 3 12 Z" stroke={c} strokeWidth="2" strokeLinejoin="round"/>
    <circle cx="12" cy="12" r="2.6" stroke={c} strokeWidth="2"/>
    <line x1="4.5" y1="19.5" x2="19.5" y2="4.5" stroke={c} strokeWidth="2" strokeLinecap="round"/>
  </svg>
);

// Farbenblind-Modus: zwei Ringe IMMER in den Okabe-Ito-Farben (Blau/Orange) —
// das Icon zeigt die Palette selbst, unabhaengig vom Schalt-Zustand.
const IconColorblind = () => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <circle cx="9.5" cy="12" r="6" stroke="rgba(0, 114, 178, 1)" strokeWidth="2"/>
    <circle cx="14.5" cy="12" r="6" stroke="rgba(230, 159, 0, 1)" strokeWidth="2"/>
  </svg>
);

// Gruene Welle: Sinuswelle mit drei synchronisierten Ampel-Punkten
const IconWave = ({ c }: { c: string }) => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <path d="M2 12 C 5 6, 8 6, 11 12 S 17 18, 22 12" stroke={c} strokeWidth="2" strokeLinecap="round"/>
    <circle cx="2.8" cy="12" r="1.8" fill={c}/>
    <circle cx="11.5" cy="12" r="1.8" fill={c}/>
    <circle cx="21" cy="12" r="1.8" fill={c}/>
  </svg>
);

// Ziel-Hotspots: Zielscheibe
const IconTarget = ({ c }: { c: string }) => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <circle cx="12" cy="12" r="8.5" stroke={c} strokeWidth="2"/>
    <circle cx="12" cy="12" r="4.5" stroke={c} strokeWidth="2"/>
    <circle cx="12" cy="12" r="1.6" fill={c}/>
  </svg>
);

// V442.7: IconCamera/IconLayers/IconRoute/IconClear entfernt (Vergleich/Fluss-Spur-Rueckbau).

// =============================================================================
// V441.7: FARBMODUS-DROPDOWN — COHTML-sichere Mechanik aus common/dropdown.tsx (V255):
// click-outside via document 'click', statische Style-Objekte statt dynamischer Props,
// Unicode-Pfeile statt Transform. TTE-gruen gestylt, Menue absolut im relative-Container.
// =============================================================================

const DropdownContainer = styled.div`
  position: relative;
  margin-bottom: 8rem;
`;

const DropdownButton = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: space-between;
  padding: 9rem 12rem;
  cursor: pointer;
  font-size: 12rem;
  font-weight: 600;
  color: ${TEXT_PRIMARY};
`;

const DropdownArrow = styled.span`
  font-size: 10rem;
  color: ${WERDER_GREEN_LIGHT};
  margin-left: 8rem;
`;

const DropdownMenu = styled.div`
  position: absolute;
  top: 100%;
  margin-top: 2rem;
  left: 0;
  right: 0;
  background: rgba(18, 26, 22, 0.98);
  border: 1rem solid rgba(50, 180, 110, 0.5);
  z-index: 1000;
  overflow: hidden;
`;

// V443.19 (F4, KORRIGIERT nach Fable-Audit F1): Background als styled-Prop statt inline-style,
// damit &:hover die Kaskade gewinnt. $selected ist Boolean (2 Klassen, kein C2-Leak).
const DropdownItemRow = styled.div<{ $selected?: boolean }>`
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 9rem 12rem;
  cursor: pointer;
  font-size: 12rem;
  background: ${p => p.$selected ? 'rgba(50, 180, 110, 0.22)' : 'transparent'};
  color: ${p => p.$selected ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.85)'};
  font-weight: ${p => p.$selected ? 600 : 'normal'};
  &:hover {
    background: ${p => p.$selected ? 'rgba(50, 180, 110, 0.28)' : 'rgba(50, 180, 110, 0.10)'};
  }
`;

const dropdownButtonOpenStyle: CSSProperties = {
  background: 'rgba(50, 180, 110, 0.2)',
  border: '1rem solid rgba(50, 180, 110, 0.6)',
};

const dropdownButtonClosedStyle: CSSProperties = {
  background: 'rgba(50, 180, 110, 0.12)',
  border: '1rem solid rgba(50, 180, 110, 0.4)',
};

// V443.19: dropdownItemSelectedStyle/dropdownItemNormalStyle ENTFERNT —
// Background/Color/FontWeight jetzt in DropdownItemRow via $selected-Prop
// (inline-style ueberschrieb &:hover, Fable-Audit F1).

// Kleiner Farbpunkt je Modus im Dropdown (visualisiert die dominante Skala des Modus)
const ModeDot = styled.div<{ $color: string }>`
  width: 8rem;
  height: 8rem;
  background: ${p => p.$color};
  margin-right: 8rem;
  flex-shrink: 0;
`;

// =============================================================================
// Tageszeit-Block (V441.7: EIN Block — Kopfzeile mit Label + "Jetzt"-Chip + Uhrzeit, darunter Slider)
// =============================================================================

const SliderContainer = styled.div`
  padding: 10rem 12rem 12rem 12rem;
  background: rgba(0, 0, 0, 0.15);
  border: 1rem solid ${BORDER};
  margin-bottom: 8rem;
`;

const SliderHeader = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 8rem;
`;

const SliderLabel = styled.div`
  flex: 1 1 0%;
  font-size: 11rem;
  color: ${TEXT_SECONDARY};
`;

// V442.11 (Zessons [6], Slider-Veredelung): Der V441.7-"Jetzt"-Chip sass frei schwebend
// zwischen Label und Uhrzeit ("Positionierung wirkt willkuerlich") und codierte seinen
// Aktiv-Zustand nur ueber eine Ton-Nuance. Jetzt ZUSTANDS-Architektur statt Schalter:
// (a) MODUS-BADGE in der Kopfzeile benennt den aktiven Zustand wortwoertlich —
//     "LIVE" (gruen, gefuellter Punkt) oder "RUECKSCHAU" (amber) — kein Raten mehr;
// (b) die Uhrzeit erscheint NUR in der Rueckschau (im Live-Modus traegt sie keine
//     Information — der alte Chip zeigte dort die stale letzte Slider-Zeit);
// (c) der Rueckweg ist ein voll breiter "Zurueck zu Live"-Button UNTER dem Slider,
//     der NUR im Rueckschau-Modus existiert — die Anwesenheit des Buttons IST der
//     zweite Zustands-Indikator (im Live-Modus gibt es nichts zurueckzusetzen).
const ModeBadge = styled.div<{ $live: boolean }>`
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 3rem 8rem;
  font-size: 9rem;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  margin-right: 10rem;
  flex-shrink: 0;
  color: ${p => p.$live ? 'rgba(120, 230, 170, 1)' : 'rgba(240, 190, 90, 1)'};
  background: ${p => p.$live ? 'rgba(50, 180, 110, 0.15)' : 'rgba(240, 190, 90, 0.12)'};
  border: 1rem solid ${p => p.$live ? 'rgba(50, 180, 110, 0.4)' : 'rgba(240, 190, 90, 0.35)'};
`;

const ModeBadgeDot = styled.div<{ $live: boolean }>`
  width: 6rem;
  height: 6rem;
  margin-right: 5rem;
  flex-shrink: 0;
  background: ${p => p.$live ? 'rgba(120, 230, 170, 1)' : 'rgba(240, 190, 90, 1)'};
`;

const BackToLiveButton = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: center;
  margin-top: 8rem;
  padding: 7rem 10rem;
  font-size: 11rem;
  font-weight: 600;
  cursor: pointer;
  color: ${WERDER_GREEN_LIGHT};
  background: rgba(50, 180, 110, 0.15);
  border: 1rem solid rgba(50, 180, 110, 0.4);
  &:hover {
    background: rgba(50, 180, 110, 0.25);
  }
`;

// V442.11: Zeit-Marker unter dem Track — Drei-Zellen-Konstruktion (V441.23b-Lehre:
// space-between zentriert nur bei GLEICH breiten Labels; drei flex-1-Zellen mit eigener
// Ausrichtung setzen die Mitte IMMER exakt auf W/2, sprach- und laengenrobust).
const TimeTickRow = styled.div`
  display: flex;
  flex-direction: row;
  margin-top: 4rem;
`;

const TimeTick = styled.div<{ $align: 'flex-start' | 'center' | 'flex-end' }>`
  flex: 1 1 0%;
  display: flex;
  flex-direction: row;
  justify-content: ${p => p.$align};
  font-size: 9rem;
  color: ${TEXT_SECONDARY};
  white-space: nowrap;
`;

// V442.12 (Hygiene): $dimmed-Prop entfernt — die Uhrzeit existiert seit V442.11 nur noch
// im Rueckschau-Modus, ein gedimmter Zustand kommt nicht mehr vor.
const SliderValue = styled.div`
  font-size: 14rem;
  font-weight: 700;
  color: ${WERDER_GREEN_LIGHT};
  min-width: 48rem;
  text-align: right;
  white-space: nowrap;
`;

const SliderTrack = styled.div`
  height: 6rem;
  background: rgba(255, 255, 255, 0.15);
  position: relative;
  cursor: pointer;
`;

// V443.34 (M2): $percent aus styled-props entfernt (CSS-Leak-Bugklasse V443.19 P1/P2).
// $dimmed bleibt (boolean, max 2 Klassen). Position als inline-style.
const SliderFill = styled.div<{ $dimmed?: boolean }>`
  position: absolute;
  top: 0;
  left: 0;
  height: 100%;
  background: ${p => p.$dimmed ? 'rgba(255, 255, 255, 0.3)' : 'rgba(30, 144, 83, 1)'};
`;

const SliderThumb = styled.div<{ $dimmed?: boolean }>`
  position: absolute;
  top: -5rem;
  width: 16rem;
  height: 16rem;
  margin-left: -8rem;
  background: ${p => p.$dimmed ? 'rgba(255, 255, 255, 0.5)' : WERDER_GREEN_LIGHT};
  cursor: grab;
  &:hover {
    background: white;
  }
`;

// V442.7: FunctionButton + ButtonRow/ButtonRowItem entfernt — ihre einzigen Nutzer
// (Momentaufnahme-Button, Spur-loeschen-Button) sind mit dem Vergleich/Fluss-Spur-
// Rueckbau weggefallen.

// =============================================================================
// V441.7: LEGENDE ALS FARBBALKEN — zusammenhaengende Segmente (je flex:1) statt
// Swatch/Label-Paare; Beschriftung in einer Zeile darunter (V441.23b: drei gleich
// breite Zellen statt space-between, Begruendung dort). Kein linear-gradient
// (Cohtml-Risiko vermieden — harte Stufen entsprechen ohnehin der 5-Stopp-Rampe
// des Backends besser als ein geglaetteter Verlauf).
// =============================================================================

// V441.37 (Jens: "die Skala im UI koennen wir dann als Gauge Balken mit fliessenden
// Farbuebergaengen darstellen"): EIN Element mit 9-Stopp-Gradient statt 5 harter Segmente.
// WARUM DAS JETZT GEHT, obwohl der alte Kommentar hier "kein linear-gradient (Cohtml-Risiko)"
// festhielt: die Annahme ist am eigenen Frontend WIDERLEGT — linear-gradient laeuft dort bereits
// an zehn produktiven Stellen (MobilityHubPanel, transit-operations). Ein Multi-Stop-Gradient ist
// kein anderes Feature, nur mehr Parameter. Genau die Sorte "reicht schon"-Annahme, die man
// nachpruefen muss, statt sie weiterzutragen.
// Die Stopp-POSITIONEN sind aequidistant (0/12.5/.../100%) und spiegeln damit exakt die
// Backend-Achse goodness 1..0 — links frei, rechts Stillstand.
const LegendBar = styled.div<{ $gradient: string }>`
  display: flex;
  flex-direction: row;
  height: 10rem;
  margin-bottom: 4rem;
  background: ${p => p.$gradient};
`;

// V441.23b (AUDIT-FUND, Wiederholung der V441.17-Fehlerklasse): Die Zeile stand auf
// justify-content: space-between mit DREI Labels ueber FUENF Farbsegmenten. Bei space-between
// liegt die Mitte des mittleren Items aber nur dann bei 50%, wenn das linke und das rechte
// Label GLEICH BREIT sind — sie sind es nicht ("wenig" ~30rem gegen "viel Verkehr /
// ueberlastet" ~110rem). Nachgerechnet fuer die 400rem-Panelbreite (~368rem Leiste):
//   gap = (368 - 170) / 2 = 99  =>  Mitte von Label 2 bei 30 + 99 + 15 = 144rem
// Die Leistenmitte liegt bei 184rem, das Segment "Sandgold" reicht von 147 bis 221 —
// das Label "mittel" stand also 40rem zu weit links und damit unter BLATTGRUEN statt ueber
// Sandgold. Genau der Befund, den Jens in V441.17 gemeldet hatte, nur eine Ebene tiefer.
// LOESUNG: drei gleich breite Zellen (flex 1 1 0%) mit eigener Ausrichtung. Die Mitte von
// Zelle 2 liegt damit IMMER exakt bei W/2 — unabhaengig von Textlaenge und Sprache, also
// auch fuer Lokalisierungen robust (eine reine Flexbox-Konstruktion, Gameface-Kernfeature).
// nowrap haelt die Labels einzeilig; ein zu langes Label ragt wie bisher ueber seine Zelle
// hinaus, verschiebt aber die MITTE nicht mehr.
const LegendLabelRow = styled.div`
  display: flex;
  flex-direction: row;
  margin-bottom: 8rem;
`;

const LegendLabelSmall = styled.div<{ $align: 'flex-start' | 'center' | 'flex-end' }>`
  flex: 1 1 0%;
  display: flex;
  flex-direction: row;
  justify-content: ${p => p.$align};
  white-space: nowrap;
  font-size: 10rem;
  color: ${TEXT_SECONDARY};
`;

const LegendExtraRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  margin-bottom: 4rem;
`;

const LegendSwatch = styled.div<{ $color: string }>`
  width: 14rem;
  height: 8rem;
  background: ${p => p.$color};
  margin-right: 6rem;
  flex-shrink: 0;
`;

const LegendLabel = styled.div`
  font-size: 10.5rem;
  color: ${TEXT_SECONDARY};
  margin-right: 14rem;
`;

// =============================================================================
// COMPONENT
// =============================================================================

interface FlowRiversPanelProps {
  onClose?: () => void;
}

export default function FlowRiversPanel({ onClose }: FlowRiversPanelProps) {
  const locale = useContext(LocaleContext);
  const t = (key: string, fallback?: string) => getString(locale, key) || fallback || key;

  // Mount/Unmount-Trigger — Muster aus transit-operations/index.tsx
  useEffect(() => {
    trigger('C2VM.TLE', 'tle.setFlowRiversPanelVisible', true);
    return () => {
      trigger('C2VM.TLE', 'tle.setFlowRiversPanelVisible', false);
    };
  }, []);

  const flowRiversStateJson = useValue(flowRiversState$);

  // V441.14 (Optimierungs-Runde, Opus-Validator T3-1): Parse nur bei ECHTER Binding-Aenderung —
  // jeder Hover-Re-Render (hoveredInfo-State) fuehrte JSON.parse + Feld-Mapping sonst erneut aus
  // (Cohtml-JS ist langsamer als Browser-JS). Verhaltensidentisch: deps = der Binding-String.
  const state: FlowRiversState = useMemo(() => {
    try {
      const parsed = JSON.parse(flowRiversStateJson || '{}');
      return {
        enabled: parsed.enabled ?? defaultFlowRiversState.enabled,
        colorMode: parsed.colorMode ?? defaultFlowRiversState.colorMode,
        timeMode: parsed.timeMode ?? defaultFlowRiversState.timeMode,
        timeQuarter: parsed.timeQuarter ?? defaultFlowRiversState.timeQuarter,
        problemsOnly: parsed.problemsOnly ?? defaultFlowRiversState.problemsOnly,
        hideEmpty: parsed.hideEmpty ?? defaultFlowRiversState.hideEmpty,
        colorblind: parsed.colorblind ?? defaultFlowRiversState.colorblind,
        showGreenWave: parsed.showGreenWave ?? defaultFlowRiversState.showGreenWave,
        showHotspots: parsed.showHotspots ?? defaultFlowRiversState.showHotspots,
        hotspotState: parsed.hotspotState ?? defaultFlowRiversState.hotspotState,
        greenWaveState: parsed.greenWaveState ?? defaultFlowRiversState.greenWaveState,
        hotspotCount: parsed.hotspotCount ?? defaultFlowRiversState.hotspotCount,
        hotspotLimit: parsed.hotspotLimit ?? defaultFlowRiversState.hotspotLimit,
        hotspotLimitMax: parsed.hotspotLimitMax ?? defaultFlowRiversState.hotspotLimitMax,
        hotspotCapped: parsed.hotspotCapped ?? defaultFlowRiversState.hotspotCapped,
      };
    } catch {
      return defaultFlowRiversState;
    }
  }, [flowRiversStateJson]);

  const disabled = !state.enabled;

  // V441.7: Info-Hover-Banner (bestaetigtes Pattern GreenWavePanel — hoveredInfo/handleInfoHover)
  const [hoveredInfo, setHoveredInfo] = useState<string | null>(null);
  const handleInfoHover = (text: string) => setHoveredInfo(text);
  const handleInfoLeave = () => setHoveredInfo(null);

  // V441.7: Farbmodus-Dropdown (COHTML-sicher: click-outside via document 'click', V255-Mechanik)
  const [modeDropdownOpen, setModeDropdownOpen] = useState(false);
  const modeDropdownRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!modeDropdownOpen) return;
    const handleClickOutside = (event: MouseEvent) => {
      const target = event.target as Node;
      if (modeDropdownRef.current && !modeDropdownRef.current.contains(target)) {
        setModeDropdownOpen(false);
      }
    };
    document.addEventListener('click', handleClickOutside);
    return () => document.removeEventListener('click', handleClickOutside);
  }, [modeDropdownOpen]);

  // V441.8 (Review): Disable-Guard — wird das Feature bei OFFENEM Dropdown deaktiviert (der
  // Options-Menue-Toggle laeuft am click-outside-Listener vorbei), bliebe das Menue sonst
  // halbtransparent offen stehen (pointer-events:none) bis zum naechsten Klick irgendwo.
  useEffect(() => {
    if (disabled && modeDropdownOpen) setModeDropdownOpen(false);
  }, [disabled, modeDropdownOpen]);

  // V427.4: Tageszeit-Slider — lokaler Drag-State (Anzeige waehrend Drag), Muster GreenWavePanel
  const [isSliderDragging, setIsSliderDragging] = useState(false);
  const [localTimeQuarter, setLocalTimeQuarter] = useState<number>(state.timeQuarter);
  const sliderTrackRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!isSliderDragging) {
      setLocalTimeQuarter(state.timeQuarter);
    }
  }, [state.timeQuarter, isSliderDragging]);

  // V442.31 (Eigen-Runde, Konsistenz mit dem Limit-Slider): -1 ohne Track / ohne Breite => KEIN
  // Trigger (vorher 0 => versehentliches "0:00 Rueckschau"; ESC-Unmount raeumt die Listener,
  // aber ein Track ohne Breite waere NaN gewesen).
  const calculateSliderValue = useCallback((clientX: number): number => {
    if (!sliderTrackRef.current) return -1;
    const rect = sliderTrackRef.current.getBoundingClientRect();
    if (!(rect.width > 0)) return -1;
    const percent = Math.max(0, Math.min(100, ((clientX - rect.left) / rect.width) * 100));
    return Math.round((percent / 100) * 96);
  }, []);

  const handleSliderMouseDown = useCallback((e: React.MouseEvent<HTMLDivElement>) => {
    if (disabled) return;
    e.preventDefault();
    const newValue = calculateSliderValue(e.clientX);
    if (newValue < 0) return;
    setIsSliderDragging(true);
    setLocalTimeQuarter(newValue);
  }, [disabled, calculateSliderValue]);

  const handleSliderMouseMove = useCallback((e: MouseEvent) => {
    if (!isSliderDragging) return;
    const newValue = calculateSliderValue(e.clientX);
    if (newValue >= 0) setLocalTimeQuarter(newValue);
  }, [isSliderDragging, calculateSliderValue]);

  const handleSliderMouseUp = useCallback((e: MouseEvent) => {
    if (!isSliderDragging) return;
    const newValue = calculateSliderValue(e.clientX);
    setIsSliderDragging(false);
    if (newValue < 0) return; // Track weg: kein Trigger, Anzeige folgt dem Backend-Wert
    // V427.4: trigger on-release — jeder Trigger erzwingt Re-Aggregation im Backend
    trigger('C2VM.TLE', 'tle.setFlowRiversTimeHour', newValue);
  }, [isSliderDragging, calculateSliderValue]);

  useEffect(() => {
    if (isSliderDragging) {
      document.body.addEventListener('mousemove', handleSliderMouseMove);
      document.body.addEventListener('mouseup', handleSliderMouseUp);
      return () => {
        document.body.removeEventListener('mousemove', handleSliderMouseMove);
        document.body.removeEventListener('mouseup', handleSliderMouseUp);
      };
    }
  }, [isSliderDragging, handleSliderMouseMove, handleSliderMouseUp]);

  // V442.31 (Zessons-Wunsch): Slider "Anzahl Gebiete" 1..hotspotLimitMax unter der Hotspot-Kachel —
  // dieselbe Drag-Mechanik wie der Tageszeit-Slider (lokaler Wert waehrend des Drags, EIN Trigger
  // on-release: jeder Trigger erzwingt einen Backend-Rebuild; der Setter ignoriert unveraenderte Werte).
  const limitMax = Math.max(1, state.hotspotLimitMax || 32);
  const [isLimitDragging, setIsLimitDragging] = useState(false);
  const [localLimit, setLocalLimit] = useState<number>(state.hotspotLimit);
  const limitTrackRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!isLimitDragging) {
      setLocalLimit(state.hotspotLimit);
    }
  }, [state.hotspotLimit, isLimitDragging]);

  // Liefert -1, wenn der Track gerade nicht (mehr) existiert (Karte waehrend eines Drags per
  // Backend-Push verschwunden) oder keine Breite hat — dann wird NICHT getriggert (sonst
  // landete ein versehentliches "1" im Backend).
  const calculateLimitValue = useCallback((clientX: number): number => {
    if (!limitTrackRef.current) return -1;
    const rect = limitTrackRef.current.getBoundingClientRect();
    if (!(rect.width > 0)) return -1;
    const percent = Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
    return Math.max(1, Math.min(limitMax, 1 + Math.round(percent * (limitMax - 1))));
  }, [limitMax]);

  const handleLimitMouseDown = useCallback((e: React.MouseEvent<HTMLDivElement>) => {
    if (disabled) return;
    e.preventDefault();
    e.stopPropagation(); // Sibling der Kachel (kein Kind) — reine Vorsicht gegen Klick-Bubbling in Cohtml
    const v = calculateLimitValue(e.clientX);
    if (v < 1) return;
    setIsLimitDragging(true);
    setLocalLimit(v);
  }, [disabled, calculateLimitValue]);

  const handleLimitMouseMove = useCallback((e: MouseEvent) => {
    if (!isLimitDragging) return;
    const v = calculateLimitValue(e.clientX);
    if (v >= 1) setLocalLimit(v);
  }, [isLimitDragging, calculateLimitValue]);

  const handleLimitMouseUp = useCallback((e: MouseEvent) => {
    if (!isLimitDragging) return;
    const newValue = calculateLimitValue(e.clientX);
    setIsLimitDragging(false);
    if (newValue < 1) return; // Track weg (s. calculateLimitValue): kein Trigger, Anzeige folgt dem Backend-Wert
    setLocalLimit(newValue);
    trigger('C2VM.TLE', 'tle.setFlowRiversHotspotLimit', newValue);
  }, [isLimitDragging, calculateLimitValue]);

  useEffect(() => {
    if (isLimitDragging) {
      document.body.addEventListener('mousemove', handleLimitMouseMove);
      document.body.addEventListener('mouseup', handleLimitMouseUp);
      return () => {
        document.body.removeEventListener('mousemove', handleLimitMouseMove);
        document.body.removeEventListener('mouseup', handleLimitMouseUp);
      };
    }
  }, [isLimitDragging, handleLimitMouseMove, handleLimitMouseUp]);

  const displayLimit = isLimitDragging ? localLimit : state.hotspotLimit;
  const limitPercent = limitMax > 1 ? ((displayLimit - 1) / (limitMax - 1)) * 100 : 100;

  const handleClose = () => {
    if (onClose) onClose();
  };

  const displayQuarter = isSliderDragging ? localTimeQuarter : (state.timeMode === 5 ? state.timeQuarter : localTimeQuarter);
  const sliderHours = Math.floor(displayQuarter / 4);
  const sliderMinutes = (displayQuarter % 4) * 15;
  const sliderTimeLabel = `${String(sliderHours).padStart(2, '0')}:${String(sliderMinutes).padStart(2, '0')}`;
  const sliderIsActive = state.timeMode === 5;

  // V441.7: Modus-Definitionen fuer Dropdown + Hover-Texte (inkl. V441.5-Audit-Tooltips)
  const modeOptions = [
    // V442.30 (Loca-Audit): Fallback-Texte = de-DE-Stand (vorher stale: "Geschwindigkeit",
    // "Durchgang", "Lärm/Abgase" — Fallbacks greifen nur ohne Loca, sind aber Kommentar-Fallen).
    {
      value: 0,
      label: t('FR_ColorSpeed', 'Verkehrslage'),
      dot: state.colorblind ? FLOW_C4_CB : FLOW_C4, // V441.17: Rampen-Stopp-Namen (s. Konstanten)
      info: t('FR_TT_ModeSpeed', 'Zeigt, wie flüssig der Verkehr rollt: Grün = fließt, Dunkelrot = Stillstand. Die Menge steckt in der Liniendicke.'),
    },
    {
      value: 1,
      label: t('FR_ColorVolume', 'Verkehrsmenge'),
      dot: state.colorblind ? FLOW_C1_CB : FLOW_C1,
      info: t('FR_TT_ModeVolume', 'Färbt die Straßen nach der Zahl der Fahrzeuge zur gewählten Tageszeit — je mehr, desto kräftiger und dicker.'),
    },
    {
      value: 2,
      label: t('FR_ColorPollution', 'Lärm & Abgase'),
      dot: state.colorblind ? FLOW_C2_CB : FLOW_C2,
      info: t('FR_TT_ModePollution', 'Zeigt Lärm- und Abgasbelastung. Die Farbskala bezieht sich auf die stärkste gerade sichtbare Straße.'),
    },
    {
      value: 3,
      label: t('FR_ColorModeThrough', 'Durchgangsverkehr'),
      dot: HOTSPOT_COLOR,
      info: t('FR_TT_ModeThrough', 'Grün = Verkehr mit Ziel vor Ort, Rot = Durchgangsverkehr (Schleichwege). Stadtteile machen die Messung genauer.'),
    },
  ];
  const selectedMode = modeOptions.find(m => m.value === state.colorMode) ?? modeOptions[0];

  // V441.37: 9-Stopp-Gauge. Die Reihenfolge ist die Rampe von goodness 1 (frei, links) nach
  // goodness 0 (Stillstand, rechts); die Positionen sind aequidistant, weil GradientColor genau
  // so interpoliert (g*8, piecewise-linear). Damit zeigt die Legende exakt das Bild und nicht
  // eine Naeherung davon — die V441.17-Lehre, nur konsequent zu Ende gedacht.
  const legendStops = state.colorblind
    ? [FLOW_C4_CB, FLOW_S7_CB, FLOW_C3_CB, FLOW_S5_CB, FLOW_C2_CB, FLOW_S3_CB, FLOW_C1_CB, FLOW_S1_CB, FLOW_C0_CB]
    : [FLOW_C4, FLOW_S7, FLOW_C3, FLOW_S5, FLOW_C2, FLOW_S3, FLOW_C1, FLOW_S1, FLOW_C0];
  const legendGradient = `linear-gradient(90deg, ${legendStops
    .map((c, i) => `${c} ${(i * 100) / (legendStops.length - 1)}%`)
    .join(', ')})`;

  // Legenden-Labels je Modus (Logik unveraendert, nur Darstellung als Balken)
  const legendGood = state.colorMode === 3
    ? t('FR_LegendThroughGood', 'Anlieger & Ziele')
    : state.colorMode === 1
    ? t('FR_LegendLow', 'wenig')
    : state.colorMode === 2
    ? t('FR_LegendQuiet', 'leise/sauber')
    : t('FR_LegendFree', 'frei');
  const legendMid = state.colorMode === 3
    ? t('FR_LegendThroughMid', 'gemischt')
    : state.colorMode === 1 || state.colorMode === 2
    ? t('FR_LegendMedium', 'mittel')
    : t('FR_LegendSlow', 'zäh');
  const legendBad = state.colorMode === 3
    ? t('FR_LegendThroughBad', 'viel Durchgang')
    : state.colorMode === 1
    ? t('FR_LegendHigh', 'viel Verkehr')
    : state.colorMode === 2
    ? t('FR_LegendLoud', 'laut/belastet')
    : t('FR_LegendJam', 'Stau');
  // V441.12 (Preflight-Fund, 2 Agenten unabhaengig): Die 4. (dunkelste) Farbstufe ist im Backend
  // mode-agnostisch — GradientColor rendert c0 in JEDEM Farbmodus (goodness kann ueberall auf 0
  // saettigen). Die Legende zeigte sie nur im Geschwindigkeits-Modus; jetzt Segment immer + Label je Modus.
  const legendWorst = state.colorMode === 3
    ? t('FR_LegendThroughOnly', 'nur Durchgang')
    : state.colorMode === 1
    ? t('FR_LegendOverloaded', 'überlastet')
    : state.colorMode === 2
    ? t('FR_LegendExtreme', 'extrem')
    : t('FR_LegendStandstill', 'Stillstand');

  // V442.2 (FLACKER-FIX-Nachzug): Banner-Texte auf ZWEI Zeilen kuratiert — die alten
  // Doppel-Konkatenationen liefen bei 12rem-Schrift auf drei Zeilen und wuerden im
  // festen 52rem-Banner abgeschnitten (overflow: hidden ist nur die Wache, nicht der Plan).
  const legendInfo = t('FR_LegendFlow', 'Je dicker die Linie, desto mehr Verkehr. Die Lichtpunkte laufen in Fahrtrichtung, so schnell wie der Verkehr.');
  const timeInfo = t('FR_TimeHint', 'Die Werte je Tageszeit füllen sich über mehrere Spieltage — anfangs kann die Rückschau noch lückenhaft sein.');

  // V442.30 (Zessons [4]): Zustands-Badge + Erklaerzeile der Ziel-Hotspots (Codes s. FlowRiversState).
  // Rueckschau (timeMode != 0): kein Badge — die Kachel ist gedimmt, der Hover-Text erklaert es.
  const hotspotBadge: { tone: 'warm' | 'live' | 'none'; text: string } | null =
    !state.showHotspots || disabled || state.timeMode !== 0
      ? null
      : state.hotspotState === 2
        ? { tone: 'live', text: t('FR_HotspotsCount', 'Gebiete: {n}').replace('{n}', String(state.hotspotCount) + (state.hotspotCapped ? '+' : '')) } // V442.31: "+" = weitere signifikante Gebiete ueber dem Slider-Deckel
        : state.hotspotState === 3
          ? { tone: 'none', text: t('FR_HotspotsNone', 'keine Schwerpunkte') }
          : { tone: 'warm', text: t('FR_HotspotsWarming', 'sammelt Daten…') };
  const hotspotHintVisible = state.showHotspots && !disabled && state.timeMode === 0;

  return (
    <PanelContainer>
      {/* ---- HEADER (V442.2: GWP-Konvention — IconBox + Titel + Close) ---- */}
      <PanelHeader>
        <HeaderLeft>
          <HeaderIconBox>
            <FlowRiversIcon />
          </HeaderIconBox>
          <PanelTitle>{t('FR_PanelTitle', 'Verkehrsfluss')}</PanelTitle>
        </HeaderLeft>
        <CloseBtn onClick={handleClose}>
          <CloseIcon />
        </CloseBtn>
      </PanelHeader>

      {/* ---- INFO-HOVER-BANNER (V442.2: feste 52rem-Hoehe + Icon, GWP-Konvention) ---- */}
      <InfoBanner>
        <InfoBannerIconBox>
          <Info />
        </InfoBannerIconBox>
        <InfoBannerText>
          {hoveredInfo || t('FR_InfoDefault', 'Fahre mit der Maus über ein Element, um Details zu sehen.')}
        </InfoBannerText>
      </InfoBanner>

      {/* ---- CONTENT ---- */}
      <Content>
        {/* V442.4 [6]: Master als Feature-Karte mit Slider-Toggle (Depot-Zonen-Muster) —
            das An/Aus des ganzen Features bekommt die prominenteste Flaeche im Panel. */}
        <MasterCard
          $active={state.enabled}
          onClick={() => trigger('C2VM.TLE', 'tle.setFlowRiversEnabled', !state.enabled)}
          onMouseEnter={() => handleInfoHover(t('FR_TT_Enabled', 'Zeigt den Verkehr als fließende Bänder: je dicker, desto mehr Fahrzeuge — die Farbe folgt dem gewählten Modus.'))}
          onMouseLeave={handleInfoLeave}
        >
          <MasterRow>
            <MasterToggleTrack $active={state.enabled}>
              <MasterToggleKnob $active={state.enabled} />
            </MasterToggleTrack>
            <MasterInfo>
              <MasterTitle $active={state.enabled}>{t('FR_Enabled', 'Verkehrsfluss anzeigen')}</MasterTitle>
              <MasterDesc>{t('FR_EnabledDesc', 'Verkehr als fließende Bänder auf den Straßen')}</MasterDesc>
            </MasterInfo>
            <MasterBadge $active={state.enabled}>
              {state.enabled ? t('FR_On', 'An') : t('FR_Off', 'Aus')}
            </MasterBadge>
          </MasterRow>
        </MasterCard>

        {/* Section: Darstellung — Dropdown + Legende + Tageszeit als EIN thematischer Block */}
        <Section>
          <SectionTitle>{t('FR_SectionDisplay', 'Darstellung')}</SectionTitle>

          {/* V441.7: Farbmodus-DROPDOWN statt 2x2-Grid */}
          <DropdownContainer
            ref={modeDropdownRef}
            style={disabled ? { opacity: 0.5, pointerEvents: 'none' } : undefined}
          >
            <DropdownButton
              style={modeDropdownOpen ? dropdownButtonOpenStyle : dropdownButtonClosedStyle}
              onClick={() => !disabled && setModeDropdownOpen(!modeDropdownOpen)}
              onMouseEnter={() => handleInfoHover(selectedMode.info)}
              onMouseLeave={handleInfoLeave}
            >
              <ModeDot $color={selectedMode.dot} />
              <SettingLabel>{selectedMode.label}</SettingLabel>
              <DropdownArrow>{modeDropdownOpen ? '▲' : '▼'}</DropdownArrow>
            </DropdownButton>
            {modeDropdownOpen && (
              <DropdownMenu>
                {modeOptions.map(option => (
                  <DropdownItemRow
                    key={option.value}
                    $selected={option.value === state.colorMode}
                    onClick={() => {
                      trigger('C2VM.TLE', 'tle.setFlowRiversColorMode', option.value);
                      setModeDropdownOpen(false);
                    }}
                    onMouseEnter={() => handleInfoHover(option.info)}
                    onMouseLeave={handleInfoLeave}
                  >
                    <ModeDot $color={option.dot} />
                    {option.label}
                  </DropdownItemRow>
                ))}
              </DropdownMenu>
            )}
          </DropdownContainer>

          {/* V441.7: LEGENDE direkt beim Modus — zusammenhaengender Farbbalken + Labels */}
          <div
            style={disabled ? { opacity: 0.5 } : undefined}
            onMouseEnter={() => handleInfoHover(legendInfo)}
            onMouseLeave={handleInfoLeave}
          >
            {/* V441.12: 4. Stufe in ALLEN Modi (Backend rendert sie ueberall, s. legendWorst).
                V441.17: alle echten Rampen-Stopps — vorher fehlten welche und an einer Position
                stand eine Farbe, die GradientColor gar nicht erzeugt (s. Konstanten-Block).
                V441.37: neun Stopps als fliessender Gauge, Reihenfolge frei -> Stillstand. */}
            <LegendBar $gradient={legendGradient} />
            <LegendLabelRow>
              <LegendLabelSmall $align="flex-start">{legendGood}</LegendLabelSmall>
              <LegendLabelSmall $align="center">{legendMid}</LegendLabelSmall>
              <LegendLabelSmall $align="flex-end">{`${legendBad} / ${legendWorst}`}</LegendLabelSmall>
            </LegendLabelRow>
            <LegendExtraRow>
              <LegendSwatch $color={FLOW_NEUTRAL} />
              <LegendLabel>{t('FR_LegendNeutral', 'noch keine Daten')}</LegendLabel>
              {state.showHotspots && (
                <>
                  <LegendSwatch $color={HOTSPOT_COLOR} />
                  <LegendLabel>{t('FR_LegendHotspot', 'Ziel-Hotspot')}</LegendLabel>
                </>
              )}
            </LegendExtraRow>
          </div>

          {/* V442.11 (Zessons [6]): Tageszeit als ZUSTANDS-Block — Modus-Badge benennt
              Live/Rueckschau, Uhrzeit nur in der Rueckschau, "Zurueck zu Live" existiert
              nur solange es etwas zurueckzusetzen gibt (s. ModeBadge-Kommentar). */}
          <SliderContainer
            style={disabled ? { opacity: 0.5, pointerEvents: 'none' } : undefined}
            onMouseEnter={() => handleInfoHover(timeInfo)}
            onMouseLeave={handleInfoLeave}
          >
            <SliderHeader>
              <SliderLabel>{t('FR_TimeSlider', 'Tageszeit')}</SliderLabel>
              <ModeBadge $live={!sliderIsActive && !isSliderDragging}>
                <ModeBadgeDot $live={!sliderIsActive && !isSliderDragging} />
                {(!sliderIsActive && !isSliderDragging)
                  ? t('FR_TimeLive', 'Live')
                  : t('FR_TimeRetro', 'Rückschau')}
              </ModeBadge>
              {(sliderIsActive || isSliderDragging) && (
                <SliderValue>{sliderTimeLabel}</SliderValue>
              )}
            </SliderHeader>
            <SliderTrack
              ref={sliderTrackRef}
              onMouseDown={handleSliderMouseDown}
            >
              <SliderFill $dimmed={!sliderIsActive && !isSliderDragging} style={{ width: `${(displayQuarter / 96) * 100}%` }} />
              <SliderThumb $dimmed={!sliderIsActive && !isSliderDragging} style={{ left: `${(displayQuarter / 96) * 100}%` }} />
            </SliderTrack>
            <TimeTickRow>
              <TimeTick $align="flex-start">0:00</TimeTick>
              <TimeTick $align="center">12:00</TimeTick>
              <TimeTick $align="flex-end">24:00</TimeTick>
            </TimeTickRow>
            {sliderIsActive && (
              <BackToLiveButton
                onClick={() => !disabled && trigger('C2VM.TLE', 'tle.setFlowRiversTimeMode', 0)}
                onMouseEnter={() => handleInfoHover(t('FR_TT_BackToLive', 'Beendet die Rückschau — die Karte zeigt wieder den aktuellen Verkehr.'))}
                onMouseLeave={handleInfoLeave}
              >
                {t('FR_TimeBackToLive', 'Zurück zu Live')}
              </BackToLiveButton>
            )}
          </SliderContainer>
        </Section>

        {/* Section: Filter — V442.4 [3]: Toggle-KACHELN mit SVG-Icons (function-selection-
            Muster: Icon-Box links, Label rechts) statt Checkbox-Listenzeilen. Aktiv-Signal
            doppelt: gruene Kachel + Checkmark (Farbenblind-Robustheit).
            V442.7: letzte Sektion im Panel (Vergleich/Fluss-Spur entfernt) -> marginBottom 0. */}
        <Section style={{ marginBottom: 0, ...(disabled ? { opacity: 0.5, pointerEvents: 'none' } : {}) }}>
          <SectionTitle>{t('FR_SectionFilter', 'Filter')}</SectionTitle>
          {(() => {
            const problemsLabel = t('FR_ProblemsOnly', 'Nur Problemstellen');
            const hideEmptyLabel = t('FR_HideEmpty', 'Leere Straßen ausblenden');
            const colorblindLabel = t('FR_Colorblind', 'Farbenblind-Modus');
            const greenWaveLabel = t('FR_ShowGreenWave', 'Grüne Welle hervorheben');
            const hotspotsLabel = t('FR_ShowHotspots', 'Ziel-Hotspots');
            return (
              <>
                <ToggleTile
                  $active={state.problemsOnly}
                  onClick={() => !disabled && trigger('C2VM.TLE', 'tle.setFlowRiversProblemsOnly', !state.problemsOnly)}
                  onMouseEnter={() => handleInfoHover(t('FR_TT_ProblemsOnly', 'Blendet alles aus, was flüssig läuft — übrig bleiben stockende und stehende Abschnitte, in jedem Farbmodus.'))}
                  onMouseLeave={handleInfoLeave}
                >
                  <TileIconBox><IconWarn c={state.problemsOnly ? FLOW_C1 : ICON_DIM} /></TileIconBox>
                  <TileLabel $active={state.problemsOnly} style={tileFont(problemsLabel)}>{problemsLabel}</TileLabel>
                  {state.problemsOnly && <SyncCheckmark />}
                </ToggleTile>
                <ToggleTile
                  $active={state.hideEmpty}
                  onClick={() => !disabled && trigger('C2VM.TLE', 'tle.setFlowRiversHideEmpty', !state.hideEmpty)}
                  onMouseEnter={() => handleInfoHover(t('FR_TT_HideEmpty', 'Blendet Straßen mit kaum Verkehr aus — so bleiben nur die wirklich befahrenen Routen sichtbar.'))}
                  onMouseLeave={handleInfoLeave}
                >
                  <TileIconBox><IconEyeOff c={state.hideEmpty ? WERDER_GREEN_LIGHT : ICON_DIM} /></TileIconBox>
                  <TileLabel $active={state.hideEmpty} style={tileFont(hideEmptyLabel)}>{hideEmptyLabel}</TileLabel>
                  {state.hideEmpty && <SyncCheckmark />}
                </ToggleTile>
                <ToggleTile
                  $active={state.colorblind}
                  onClick={() => !disabled && trigger('C2VM.TLE', 'tle.setFlowRiversColorblind', !state.colorblind)}
                  onMouseEnter={() => handleInfoHover(t('FR_TT_Colorblind', 'Farbskala für Rot-Grün-Sehschwäche (Blau/Gelb/Orange, Okabe-Ito). Bleibt dauerhaft gespeichert.'))}
                  onMouseLeave={handleInfoLeave}
                >
                  <TileIconBox><IconColorblind /></TileIconBox>
                  <TileLabel $active={state.colorblind} style={tileFont(colorblindLabel)}>{colorblindLabel}</TileLabel>
                  {state.colorblind && <SyncCheckmark />}
                </ToggleTile>
                <ToggleTile
                  $active={state.showGreenWave}
                  onClick={() => !disabled && trigger('C2VM.TLE', 'tle.setFlowRiversShowGreenWave', !state.showGreenWave)}
                  onMouseEnter={() => handleInfoHover(t('FR_TT_GreenWave', 'Hebt Grüne-Welle-Korridore hervor: eine grüne Wellenlinie läuft in der Straßenmitte entlang synchronisierter Ampeln.'))}
                  onMouseLeave={handleInfoLeave}
                >
                  <TileIconBox><IconWave c={state.showGreenWave ? WERDER_GREEN_LIGHT : ICON_DIM} /></TileIconBox>{/* V442.32: GW ist gruen (Wellenlinie), nicht mehr Gold */}
                  <TileLabel $active={state.showGreenWave} style={tileFont(greenWaveLabel)}>{greenWaveLabel}</TileLabel>
                  {state.showGreenWave && <SyncCheckmark />}
                </ToggleTile>
                {state.showGreenWave && !disabled && state.greenWaveState === 3 && (
                  /* V442.34: "Option tut nichts?" — im Ausschnitt gibt es keine Korridore. Erklaerzeile
                     statt stiller Kachel (Muster FR_HotspotsNoneHint). marginBottom = Kachel-Abstand. */
                  <TileHint style={{ marginBottom: '6rem' }}>{t('FR_GreenWaveNoneHint', 'Im aktuellen Ausschnitt gibt es keine Grüne-Welle-Korridore. Sie entstehen, sobald Ampeln in TTE zu einer Sync-Gruppe zusammengeschaltet sind.')}</TileHint>
                )}
                <ToggleTile
                  $active={state.showHotspots}
                  /* V442.7: letzte Kachel der letzten Sektion. V442.28: im RUECKSCHAU-Modus
                     (timeMode != 0) gedimmt — das Backend baut Ziel-Hotspots nur aus LIVE-Daten
                     (Semantik-Gate im AggregateJob); der Toggle bleibt schaltbar, damit die
                     Wolken beim Rueckweg zu Live sofort da sind. Tooltip erklaert es.
                     V442.30 (Zessons [4]): Zustands-Badge (sammelt / n Gebiete / keine Haeufung)
                     + Erklaerzeile unter der aktiven Kachel (s. TileBadge/TileHint). */
                  style={{ marginBottom: hotspotHintVisible ? '6rem' : 0, ...(state.timeMode !== 0 ? { opacity: 0.55 } : {}) }}
                  onClick={() => !disabled && trigger('C2VM.TLE', 'tle.setFlowRiversShowHotspots', !state.showHotspots)}
                  onMouseEnter={() => handleInfoHover(state.timeMode !== 0
                    ? t('FR_TT_HotspotsRetro', 'In der Rückschau nicht verfügbar: Ziel-Hotspots gibt es nur live. „Zurück zu Live“ zeigt sie wieder an.')
                    : t('FR_TT_Hotspots', 'Zeigt, wo gerade die meisten Fahrten enden — violette Flächen markieren die gefragtesten Zielgebiete.'))}
                  onMouseLeave={handleInfoLeave}
                >
                  <TileIconBox><IconTarget c={state.showHotspots ? HOTSPOT_COLOR : ICON_DIM} /></TileIconBox>
                  <TileLabel $active={state.showHotspots} style={tileFont(hotspotsLabel)}>{hotspotsLabel}</TileLabel>
                  {hotspotBadge && <TileBadge $tone={hotspotBadge.tone}>{hotspotBadge.text}</TileBadge>}
                  {state.showHotspots && <SyncCheckmark />}
                </ToggleTile>
                {hotspotHintVisible && (
                  /* V442.31 (Zessons-Wunsch): Slider "Anzahl Gebiete" — nur sichtbar, solange die
                     Kachel aktiv ist (Live-Modus). Wert links vom Maximum ("24 / 32"); die Karte
                     zeigt die staerksten n Zielgebiete, das Badge meldet "n+", wenn es mehr gibt. */
                  <LimitCard
                    onMouseEnter={() => handleInfoHover(t('FR_TT_HotspotLimit', 'Legt fest, wie viele der gefragtesten Zielgebiete angezeigt werden. „+“ am Zähler heißt: Es gibt noch weitere.'))}
                    onMouseLeave={handleInfoLeave}
                  >
                    <SliderHeader>
                      <SliderLabel>{t('FR_HotspotLimit', 'Anzahl Gebiete')}</SliderLabel>
                      <LimitValue>
                        <LimitValueMain>{String(displayLimit)}</LimitValueMain>
                        <LimitValueMax>{`/ ${limitMax}`}</LimitValueMax>
                      </LimitValue>
                    </SliderHeader>
                    <SliderTrack ref={limitTrackRef} onMouseDown={handleLimitMouseDown}>
                      <SliderFill style={{ width: `${limitPercent}%` }} />
                      <SliderThumb style={{ left: `${limitPercent}%` }} />
                    </SliderTrack>
                    {/* V442.31 (Eigen-Runde): Skala wie beim Tageszeit-Slider (Drei-Zellen-Konstruktion) —
                        ohne Marker ist ein 1..32-Track eine Blackbox. Mitte = gerundetes Maximum/2. */}
                    <TimeTickRow>
                      <TimeTick $align="flex-start">1</TimeTick>
                      <TimeTick $align="center">{Math.round(limitMax / 2)}</TimeTick>
                      <TimeTick $align="flex-end">{limitMax}</TimeTick>
                    </TimeTickRow>
                  </LimitCard>
                )}
                {hotspotHintVisible && (
                  /* V442.31 (Eigen-Runde): bei "keine Haeufung" erklaert die Zeile das WARUM (Signifikanz
                     gegen den Stadtdurchschnitt) statt der Wolken-Legende — die Legende beschreibt etwas,
                     das gerade nicht zu sehen ist. */
                  <TileHint>{state.hotspotState === 3
                    ? t('FR_HotspotsNoneHint', 'Keine Schwerpunkte: Kein Gebiet zieht deutlich mehr Fahrten an als der Durchschnitt der Stadt — der Verkehr verteilt sich gleichmäßig.')
                    : t('FR_HotspotsHint', 'Violette Flächen zeigen, wo zuletzt die meisten Fahrten endeten. Je dichter der Kern, desto größer der Andrang; Ausbuchtungen weisen auf stark befahrene Zufahrten hin.')}</TileHint>
                )}
              </>
            );
          })()}
        </Section>

        {/* V442.7: Sektionen "Vergleich" + "Fluss-Spur" ersatzlos entfernt (Zessons Testrunde 4, [7]). */}
      </Content>
    </PanelContainer>
  );
}
