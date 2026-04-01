import { CSSProperties, useContext } from "react";
import styled from "styled-components";

import { call } from "cs2/api";

import { LocaleContext } from "@/context";
import { getString } from "@/localisations";

import Button from "@/components/common/button";
import Radio from "@/components/common/radio";
import Scrollable from "@/components/common/scrollable";
import Divider from "@/components/main-panel/items/divider";

const Label = styled.div<{dim?: boolean}>`
  color: ${props => props.dim ? "var(--textColorDim)" : "var(--textColor)"};
  flex-grow: 1;
  flex-shrink: 1;
  flex-basis: auto;
  display: inline;
`;

const Row = styled.div<{hoverEffect?: boolean}>`
  padding: 0.25em 0.5em;
  width: 100%;
  display: flex;
  align-items: center;
  &:hover {
    background: ${props => props.hoverEffect ? "rgba(255, 255, 255, 0.08)" : "transparent"};
  }
`;

const ItemContainerStyle: CSSProperties = {
  display: "flex",
  flexDirection: "column",
  flex: 1,
};

const BackButton = () => {
  const clickHandler = () => {
    call("C2VM.TLE", "CallSetActiveCustomPhaseIndex", JSON.stringify({key: "ManualSignalGroup", value: 0}));
  };
  return (
    <Row hoverEffect={true} onClick={clickHandler}>
      <Button label="Back" />
    </Row>
  );
};

function Item(props: {data: MainPanelItemCustomPhase}) {
  const locale = useContext(LocaleContext);
  const clickHandler = () => {
    call("C2VM.TLE", "CallSetActiveCustomPhaseIndex", JSON.stringify({key: "ManualSignalGroup", value: props.data.index + 1}));
  };
  return (
    <Row onClick={clickHandler}>
      <Radio isChecked={props.data.manualSignalGroup == props.data.index + 1} />
      <Label dim={true}>
        {getString(locale, "Phase") + " #" + (props.data.index + 1)}
      </Label>
    </Row>
  );
}

export default function ManualControlPanel(props: {items: MainPanelItem[]}) {
  const locale = useContext(LocaleContext);
  return (
    <>
      <Scrollable style={{flex: 1}} contentStyle={ItemContainerStyle}>
        <Row>
          <Label dim={false}>{getString(locale, "ManualControl")}</Label>
        </Row>
        {props.items.map((item, idx) => item.itemType == "customPhase" && <Item key={`phase-${idx}`} data={item} />)}
      </Scrollable>
      <Divider />
      <BackButton />
    </>
  );
}