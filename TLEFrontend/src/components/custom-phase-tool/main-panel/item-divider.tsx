import { useContext, useMemo } from "react";
import styled from "styled-components";

import { bindValue, call, useValue } from "cs2/api";

import { LocaleContext } from "@/context";
import { getString } from "@/localisations";

import LinkVariant from "@/components/common/icons/link-variant";
import LinkVariantOff from "@/components/common/icons/link-variant-off";
import Tooltip from "@/components/common/tooltip";
import TooltipContainer from "@/components/common/tooltip-container";

// V420.45: Binding für Sequential Mode Check
const mainPanel$ = bindValue<string>("C2VM.TLE", "GetMainPanel", "{}");

const Container = styled.div`
  display: flex;
  align-items: center;
`;

const Divider = styled.div<{invisible?: boolean}>`
  height: 4px;
  background-color: ${props => props.invisible ? "transparent" : "rgba(255, 255, 255, 0.1)"};
  border-radius: 2px;
  flex-grow: 1;
  flex-shrink: 1;
  flex-basis: auto;
  margin: 0.25em;
`;

const IconContainer = styled.div<{disabled?: boolean}>`
  display: flex;
  border-radius: 0.2em;
  opacity: ${props => props.disabled ? 0.35 : 1};
  cursor: ${props => props.disabled ? "not-allowed" : "pointer"};
  &:hover {
    background: ${props => props.disabled ? "transparent" : "rgba(255, 255, 255, 0.12)"};
  }
`;

const IconStyle = {
  color: "var(--textColorDim)",
  width: "1.0em",
  height: "1.0em",
  fontSize: "1.0em"
};

const DisabledIconStyle = {
  ...IconStyle,
  color: "rgba(255, 255, 255, 0.25)"
};

// V420.45: Tooltip-Komponente mit ausführlicher Erklärung
function LinkPhaseTooltipContent({ link, disabled, locale }: { link: boolean; disabled: boolean; locale: string }) {
  if (disabled) {
    return (
      <TooltipContainer>
        <div style={{ fontWeight: 600, marginBottom: '4rem' }}>
          {getString(locale, "LinkPhaseDisabled") || "Phase linking not available"}
        </div>
        <div style={{ color: 'rgba(255, 255, 255, 0.7)', lineHeight: 1.4 }}>
          {getString(locale, "LinkPhaseDisabledTooltip") || "This feature is only active in Standard mode (Priority). In Sequential mode, phases always run in order — linking would have no effect."}
        </div>
      </TooltipContainer>
    );
  }

  return (
    <TooltipContainer>
      <div style={{ fontWeight: 600, marginBottom: '4rem' }}>
        {link
          ? (getString(locale, "LinkPhase") || "Link Phase")
          : (getString(locale, "UnlinkPhase") || "Unlink Phase")
        }
      </div>
      <div style={{ color: 'rgba(255, 255, 255, 0.7)', lineHeight: 1.4 }}>
        {link
          ? (getString(locale, "LinkPhaseTooltip") || "Links this phase with the next one. Both phases are treated as a group.")
          : (getString(locale, "UnlinkPhaseTooltip") || "Removes the link to the next phase.")
        }
      </div>
    </TooltipContainer>
  );
}

export default function ItemDivider(props: {index: number, linked: boolean}) {
  const locale = useContext(LocaleContext);

  // V420.45: Parse MainPanel JSON um useSequentialPhases zu prüfen
  const mainPanelJson = useValue(mainPanel$) ?? "{}";
  const isSequentialMode = useMemo(() => {
    try {
      const data = JSON.parse(mainPanelJson);
      const items = data?.items ?? [];
      const summary = items.find((i: any) => i.itemType === 'trafficSummary');
      return summary?.useSequentialPhases === true;
    } catch {
      return false;
    }
  }, [mainPanelJson]);

  const clickHandler = () => {
    // V420.45: Nicht klickbar im Sequential Mode
    if (isSequentialMode) return;
    call("C2VM.TLE", "CallUpdateCustomPhaseData", JSON.stringify({key: "LinkedWithNextPhase", index: props.index}));
  };

  return (
    <Container>
      <Divider invisible={props.linked} style={{borderTopRightRadius: 0, borderBottomRightRadius: 0}} />
      <Tooltip
        position="right"
        tooltip={<LinkPhaseTooltipContent link={!props.linked} disabled={isSequentialMode} locale={locale} />}
      >
        <IconContainer onClick={clickHandler} disabled={isSequentialMode}>
          {props.linked && <LinkVariantOff style={isSequentialMode ? DisabledIconStyle : IconStyle} />}
          {!props.linked && <LinkVariant style={isSequentialMode ? DisabledIconStyle : IconStyle} />}
        </IconContainer>
      </Tooltip>
      <Divider invisible={props.linked} style={{borderTopLeftRadius: 0, borderBottomLeftRadius: 0}} />
    </Container>
  );
}
