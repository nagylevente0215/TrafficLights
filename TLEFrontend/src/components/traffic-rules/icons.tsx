// V444.0 Opus-5.5-Design: Wappenschild mit Haekchen — "Verkehrsregeln aktiv/durchgesetzt".
// Einzigartige Silhouette im TTE-Icon-Set, 2 SVG-Elemente = sauber lesbar bei 18px+26px.

// V444.0: Service-Fahrzeug-Icons — BESTAND aus transit-operations/index.tsx (V443.18 Fable R2).
// Hier in 18x18 fuer die ServiceCards. Gleiche viewBox 0 0 18 18 wie das Original,
// nur width/height auf 18 statt 28 (Panel-Kontext statt Verkehrsleitzentrale).
const SVC_COLOR = 'rgba(255,255,255,0.85)';

export const SvcGarbageIcon18 = () => (
  <svg width="18" height="18" viewBox="0 0 18 18" fill="none">
    <path d="M2.2 12.4 L2.2 9.6 L3.8 6.3 L10.7 6.3 L10.7 12.4" stroke={SVC_COLOR} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M3.4 8.4 L10.7 8.4" stroke={SVC_COLOR} strokeWidth="1.1" strokeLinecap="round" opacity="0.5" />
    <path d="M10.7 12.4 L10.7 7.3 C10.7 6.8 11.1 6.4 11.6 6.4 L13.8 6.4 C14.4 6.4 14.9 6.7 15.2 7.3 L15.8 8.5 L15.8 12.4" stroke={SVC_COLOR} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="5" cy="12.4" r="1.5" stroke={SVC_COLOR} strokeWidth="1.3" />
    <circle cx="13.2" cy="12.4" r="1.5" stroke={SVC_COLOR} strokeWidth="1.3" />
    <path d="M6.5 12.4 L11.7 12.4" stroke={SVC_COLOR} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

export const SvcPostIcon18 = () => (
  <svg width="18" height="18" viewBox="0 0 18 18" fill="none">
    <path d="M2.2 12.4 L2.2 6.5 C2.2 5.9 2.7 5.5 3.3 5.5 L10.3 5.5 L10.3 12.4" stroke={SVC_COLOR} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M10.3 8.1 L12.5 8.1 C13.1 8.1 13.6 8.4 13.9 8.9 L15.3 10.7 C15.6 11 15.8 11.4 15.8 11.8 L15.8 12.4" stroke={SVC_COLOR} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M3.05 6.4 L6.25 9.0 L9.45 6.4" stroke={SVC_COLOR} strokeWidth="1.0" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="5" cy="12.4" r="1.5" stroke={SVC_COLOR} strokeWidth="1.3" />
    <circle cx="13" cy="12.4" r="1.5" stroke={SVC_COLOR} strokeWidth="1.3" />
    <path d="M6.5 12.4 L11.5 12.4" stroke={SVC_COLOR} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

export const SvcMaintenanceIcon18 = () => (
  <svg width="18" height="18" viewBox="0 0 18 18" fill="none">
    <path d="M10.0 3.4 L10.8 4.3 M13.6 3.4 L12.8 4.3" stroke={SVC_COLOR} strokeWidth="1.1" strokeLinecap="round" />
    <path d="M10.7 5.8 A1.1 1.1 0 0 1 12.9 5.8 Z" fill={SVC_COLOR} />
    <path d="M2.37 5.62 A1.05 1.05 0 1 0 3.4 4.75" stroke={SVC_COLOR} strokeWidth="1.1" strokeLinecap="round" />
    <path d="M4.15 6.55 L7.0 8.9" stroke={SVC_COLOR} strokeWidth="1.2" strokeLinecap="round" />
    <path d="M2.2 12.4 L2.2 9.2 L9.6 9.2 L9.6 12.4" stroke={SVC_COLOR} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M9.6 12.4 L9.6 6.7 C9.6 6.2 10 5.8 10.5 5.8 L13.5 5.8 C14.1 5.8 14.7 6.1 15 6.7 L15.8 8.3 L15.8 12.4" stroke={SVC_COLOR} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="4.7" cy="12.4" r="1.5" stroke={SVC_COLOR} strokeWidth="1.3" />
    <circle cx="12.9" cy="12.4" r="1.5" stroke={SVC_COLOR} strokeWidth="1.3" />
    <path d="M6.2 12.4 L11.4 12.4" stroke={SVC_COLOR} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

export const SvcPoliceIcon18 = () => (
  <svg width="18" height="18" viewBox="0 0 18 18" fill="none">
    <rect x="8.5" y="5" width="2.6" height="1.3" fill={SVC_COLOR} />
    <path d="M2.2 12.4 L2.2 10.7 C2.2 10 2.7 9.5 3.4 9.3 L5.6 9 L7.3 7.2 C7.6 6.8 8.1 6.6 8.6 6.6 L11 6.6 C11.5 6.6 12 6.8 12.3 7.2 L14 9 L15 9.3 C15.5 9.5 15.8 9.9 15.8 10.4 L15.8 12.4" stroke={SVC_COLOR} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M7.4 10.8 L10.6 10.8" stroke={SVC_COLOR} strokeWidth="1.2" strokeLinecap="round" opacity="0.55" />
    <circle cx="5.3" cy="12.4" r="1.6" stroke={SVC_COLOR} strokeWidth="1.3" />
    <circle cx="12.7" cy="12.4" r="1.6" stroke={SVC_COLOR} strokeWidth="1.3" />
    <path d="M6.9 12.4 L11.1 12.4" stroke={SVC_COLOR} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

// V444.5: Pause-im-Kreis — "Service pausiert/blockiert" (Waiting-Badge, currentColor).
export const WaitPauseIcon = () => (
  <svg width="12" height="12" viewBox="0 0 24 24" fill="none">
    <circle cx="12" cy="12" r="9.5" stroke="currentColor" strokeWidth="2"/>
    <line x1="9" y1="7.5" x2="9" y2="16.5" stroke="currentColor" strokeWidth="2.8" strokeLinecap="round"/>
    <line x1="15" y1="7.5" x2="15" y2="16.5" stroke="currentColor" strokeWidth="2.8" strokeLinecap="round"/>
  </svg>
);

// V444.7: Play-Dreieck-im-Kreis — "Service aktiv, Warteschlange wird abgebaut" (Active-Badge).
export const DispatchPlayIcon = () => (
  <svg width="10" height="10" viewBox="0 0 24 24" fill="none">
    <circle cx="12" cy="12" r="9.5" stroke="currentColor" strokeWidth="2"/>
    <path d="M9.5 6.5L18 12L9.5 17.5Z" fill="currentColor"/>
  </svg>
);

// V444.3: Mode-Button Icons — currentColor erbt die Button-Textfarbe (weiss/grau)
export const ModeOffIcon = () => (
  <svg width="14" height="14" viewBox="0 0 24 24" fill="none">
    <rect x="5" y="11" width="14" height="11" rx="2" stroke="currentColor" strokeWidth="2" strokeLinejoin="round"/>
    <path d="M8 11V7a4 4 0 0 1 8 0" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"/>
  </svg>
);

// V444.3: EKG-Puls — "System passt sich automatisch an" (kein Bestandskonflikt: DynPhase-Impuls V443.16 ENTFERNT)
export const ModeAdaptiveIcon = () => (
  <svg width="14" height="14" viewBox="0 0 24 24" fill="none">
    <polyline points="2 12 7 12 10 4 14 20 17 12 22 12" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"/>
  </svg>
);

// V444.3: 3-Bahnen-Equalizer — "User definiert die Einstellungen" (DynPhase-Bestand-Konvention)
export const ModeManualIcon = () => (
  <svg width="14" height="14" viewBox="0 0 18 18" fill="none">
    <path d="M2.5 4.5 L15.5 4.5" stroke="currentColor" strokeWidth="1.3" strokeLinecap="round"/>
    <path d="M2.5 9 L15.5 9" stroke="currentColor" strokeWidth="1.3" strokeLinecap="round"/>
    <path d="M2.5 13.5 L15.5 13.5" stroke="currentColor" strokeWidth="1.3" strokeLinecap="round"/>
    <circle cx="11" cy="4.5" r="1.8" fill="currentColor"/>
    <circle cx="6" cy="9" r="1.8" fill="currentColor"/>
    <circle cx="12" cy="13.5" r="1.8" fill="currentColor"/>
  </svg>
);

export const TrafficRulesIcon = () => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <path d="M12 2.5L4 6.5v5c0 5.5 3.4 10 8 11.5 4.6-1.5 8-6 8-11.5v-5z" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinejoin="round" fill="none"/>
    <polyline points="8.5,12.5 11,15 16,9.5" stroke="rgba(255,255,255,0.85)" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" fill="none"/>
  </svg>
);

// 26x26 Header-Variante (Flow-Rivers-Konvention: 26px in 36rem HeaderIconBox)
export const TrafficRulesHeaderIcon = () => (
  <svg width="26" height="26" viewBox="0 0 24 24" fill="none">
    <path d="M12 2.5L4 6.5v5c0 5.5 3.4 10 8 11.5 4.6-1.5 8-6 8-11.5v-5z" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinejoin="round" fill="none"/>
    <polyline points="8.5,12.5 11,15 16,9.5" stroke="rgba(255,255,255,0.85)" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" fill="none"/>
  </svg>
);
