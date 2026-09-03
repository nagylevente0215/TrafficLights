// V443.23: TTE-eigenes Fussgaenger-Icon (stroke-basiert, aus PrioRadioTile-Vorlage).
// Ersetzt MDI walk (fill-path). stopLine-Prop bleibt fuer Overlay-Unterscheidung.
import { SVGProps } from "react";

interface WalkProps extends SVGProps<SVGSVGElement> {
  stopLine: boolean
};

export default function Walk(props: WalkProps) {
  return (
    <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 18 18" fill="none"
      stroke="rgba(255, 255, 255, 0.9)" strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" {...props}>
      {/* Kopf */}
      <circle cx="9.6" cy="3.4" r="1.6" strokeWidth="1.3" />
      {/* Koerper */}
      <path d="M9.3 5.6 L8.7 9.6" />
      {/* Linkes Bein */}
      <path d="M8.7 9.6 L6.6 14.4" />
      {/* Rechtes Bein */}
      <path d="M8.7 9.6 L10.6 12.4 L10.9 14.6" />
      {/* Arme */}
      <path d="M9.2 6.4 L6.6 8.4" strokeWidth="1.3" />
      <path d="M9.2 6.4 L11.8 8" strokeWidth="1.3" />
      {/* Zebrastreifen-Linie (nur bei StopLine) */}
      {props.stopLine && <path d="M2 16.5 L16 16.5" strokeWidth="1.5" />}
    </svg>
  );
}
