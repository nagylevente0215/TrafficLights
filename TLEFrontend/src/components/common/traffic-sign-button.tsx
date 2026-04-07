import styled from 'styled-components';

import WalkPath from './icons/walk-path';
import HumanMalePath from './icons/human-male-path';

// V421.06: TTE-Farbpalette
const SIGNAL_GREEN = 'rgba(30, 144, 83, 1)';   // WERDER_GREEN
const SIGNAL_RED = 'rgba(255, 80, 80, 1)';     // FLOW_HIGH
const SIGNAL_BLUE = 'rgba(100, 140, 200, 1)';  // Mattes Blau (Yield)
const SIGNAL_BG = 'rgba(20, 20, 20, 1)';       // Button-Background
const SIGNAL_DISABLED = 'rgba(100, 100, 100, 0.4)';

// V421.06: MDI Arrow SVG Paths (Apache 2.0)
const ARROW_PATHS: Record<string, string> = {
  '←': 'M20,9V15H12V19.84L4.16,12L12,4.16V9H20Z',                                    // arrow-left-bold
  '↑': 'M15,20H9V12H4.16L12,4.16L19.84,12H15V20Z',                                   // arrow-up-bold
  '→': 'M4,15V9H12V4.16L19.84,12L12,19.84V15H4Z',                                    // arrow-right-bold
  '↶': 'M12.5,8C9.85,8 7.45,9 5.6,10.6L2,7V16H11L7.38,12.38C8.77,11.22 10.54,10.5 12.5,10.5C16.04,10.5 19.05,12.81 20.1,16L22.47,15.22C21.08,11.03 17.15,8 12.5,8Z',  // undo-variant (U-Turn RHT)
  '↷': 'M11.5,8C14.15,8 16.55,9 18.4,10.6L22,7V16H13L16.62,12.38C15.23,11.22 13.46,10.5 11.5,10.5C7.96,10.5 4.95,12.81 3.9,16L1.53,15.22C2.92,11.03 6.85,8 11.5,8Z'   // redo-variant (U-Turn LHT)
};

// V421.06: Eckige Buttons (TTE-Konvention, kein border-radius)
const Button = styled.div`
  width: 30rem;
  height: 30rem;
  &:hover {
    transform: scale(1.08);
  }
`;

export default function TrafficSignButton(props: {
  allow: boolean,
  variant: "traffic-light" | "sign" | "pedestrian",
  sign: "←" | "↑" | "→" | "↶" | "↷",
  state: CustomPhaseSignalState,
  style?: React.CSSProperties,
  onClick: React.MouseEventHandler<HTMLDivElement>
}) {
  let border = "#01619e";
  let backgroundColor = "#000000";
  let signColor = "black";

  if (props.variant == "sign") {
    border = props.allow ? "#01619e" : "#DA2121";
    backgroundColor = props.allow ? "#01619e" : "#E0E0E0";
    signColor = props.allow ? "white" : "black";
  }
  // V421.06: TTE-Farbpalette für Traffic-Light und Pedestrian
  if (props.variant == "traffic-light" || props.variant == "pedestrian") {
    border = SIGNAL_BG;
    backgroundColor = SIGNAL_BG;
    if (props.state == "none") {
      signColor = SIGNAL_DISABLED;
    } else if (props.state == "go") {
      signColor = SIGNAL_GREEN;
    } else if (props.state == "yield") {
      signColor = SIGNAL_BLUE;
    } else {
      signColor = SIGNAL_RED;
    }
  }

  const arrowPath = ARROW_PATHS[props.sign] || ARROW_PATHS['↑'];

  return (
    <Button onClick={props.onClick} style={props.style}>
      <svg width="100%" height="100%" viewBox="0 0 100 100">
        {/* V421.06: Eckiger Button-Rahmen statt Kreis */}
        {props.state != "none" && <rect x="5" y="5" width="90" height="90" stroke={border} strokeWidth="10" fill={backgroundColor} />}
        {/* V421.06: SVG-Pfeil statt Unicode-Text (transform-Pattern wie WalkPath) */}
        {props.variant != "pedestrian" && (
          <path fill={signColor} d={arrowPath} transform="translate(20, 20) scale(2.5 2.5)" />
        )}
        {props.variant == "pedestrian" && props.state == "go" && <WalkPath fill={signColor} transform="translate(10, 10) scale(3.5 3.5)" />}
        {props.variant == "pedestrian" && props.state != "go" && <HumanMalePath fill={signColor} transform="translate(9, 8) scale(3.5 3.5)" />}
        {!props.allow && props.variant == "sign" && <rect x="5" y="45" width="90" height="10" transform="rotate(45 50 50)" fill={border} />}
      </svg>
    </Button>
  );
}
