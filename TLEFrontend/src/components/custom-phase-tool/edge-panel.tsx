import { useCallback, useContext, useEffect, useRef } from 'react';
import { registerPanel, unregisterPanel } from './positionRegistry';
import styled from 'styled-components';

import { call } from 'cs2/api';

import { CityConfigurationContext } from '@/context';

import { EdgeGroupMaskOptions } from "@/constants";

import Lane from './lane';
import LinkVariantOff from '@/components/common/icons/link-variant-off';

// V421.11: Werder-Grün Design Tokens — TTE Markenidentität
const WERDER_BORDER = 'rgba(30, 144, 83, 0.50)';   // V421.15: Rahmen kenntlicher (0.35 → 0.50)
const WERDER_GLOW = 'rgba(30, 144, 83, 0.12)';     // Inner Glow
const WERDER_DIVIDER = 'rgba(30, 144, 83, 0.30)';  // Trenner
const WERDER_HOVER = 'rgba(30, 144, 83, 0.20)';    // Hover-Highlight

// V421.11: Container mit CSS Variable für Zoom-Scale
// V421.12: --panel-scale Default hier setzen (Cohtml ignoriert var()-Fallbacks!)
// V421.18: pointer-events: none — verhindert Hit-Testing auf freier Fläche (Performance)
const Container = styled.div`
  --panel-scale: 1;
  position: fixed;
  transform: translate(-50%) scale(var(--panel-scale));
  margin: -10rem 0 0 -10rem;
  z-index: -1;
  pointer-events: none;
`;

// V421.11: Content mit Werder-Grün Rahmen und Inner Glow
const Content = styled.div`
  background-color: var(--panelColorNormal);
  backdrop-filter: var(--panelBlur);
  color: var(--textColor);
  flex: 1;
  position: relative;
  padding: 8rem;
  border: 1px solid ${WERDER_BORDER};
  box-shadow: inset 0 0 0 1px ${WERDER_GLOW};
`;

// V421.18: pointer-events: auto — Lanes müssen klickbar bleiben
const LaneContainer = styled.div`
  display: flex;
  flex-direction: row;
  justify-content: center;
  align-items: flex-start;
  align-content: center;
  margin: 0 0 8rem 0;
  pointer-events: auto;
`;

const Column = styled.div`
  padding: 0rem;
  display: flex;
  flex: 0 1 auto;
`;

// V421.11: Vertikaler Trenner — dashed, Werder-Grün
const Divider = styled.div`
  height: 100%;
  width: 0;
  border-left: 1rem solid ${WERDER_DIVIDER};
  margin: 0 8rem;
`;

// V421.11: Horizontaler Trenner — solid, Werder-Grün
const HorizontalDivider = styled.div`
  height: 0;
  width: auto;
  border-top: 1px solid ${WERDER_DIVIDER};
  margin: 8rem -8rem;
`;

// V421.11: Unlink-Button mit Werder-Grün Hover
// V421.18: pointer-events: auto — Button muss klickbar bleiben
const IconContainer = styled.div`
  display: flex;
  justify-content: center;
  align-items: center;
  padding: 4rem 12rem;
  background: ${WERDER_GLOW};
  transition: background 0.15s ease;
  pointer-events: auto;
  &:hover {
    background: ${WERDER_HOVER};
  }
  &:active {
    background: ${WERDER_DIVIDER};
  }
`;

// V421.15: Link-Icon 20% kleiner (24 → 20rem)
const IconStyle = {
  color: "var(--textColorDim)",
  width: "16rem",
  height: "16rem",
  margin: "3rem"
};

function GetCustomPhaseLane(edge: EdgeInfo, index: number, type: CustomPhaseLaneType): CustomPhaseLane {
  const result: CustomPhaseLane = {
    type: type,
    left: "stop",
    straight: "stop",
    right: "stop",
    uTurn: "stop",
    all: "stop"
  }
  if (type == "carLane") {
    result.left = (edge.m_EdgeGroupMask.m_Car.m_Left.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.left;
    result.straight = (edge.m_EdgeGroupMask.m_Car.m_Straight.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.straight;
    result.right = (edge.m_EdgeGroupMask.m_Car.m_Right.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.right;
    result.uTurn = (edge.m_EdgeGroupMask.m_Car.m_UTurn.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.uTurn;
    result.left = (edge.m_EdgeGroupMask.m_Car.m_Left.m_YieldGroupMask & (1 << index)) != 0 ? "yield" : result.left;
    result.straight = (edge.m_EdgeGroupMask.m_Car.m_Straight.m_YieldGroupMask & (1 << index)) != 0 ? "yield" : result.straight;
    result.right = (edge.m_EdgeGroupMask.m_Car.m_Right.m_YieldGroupMask & (1 << index)) != 0 ? "yield" : result.right;
    result.uTurn = (edge.m_EdgeGroupMask.m_Car.m_UTurn.m_YieldGroupMask & (1 << index)) != 0 ? "yield" : result.uTurn;
    result.left = edge.m_CarLaneLeftCount <= 0 ? "none" : result.left;
    result.straight = edge.m_CarLaneStraightCount <= 0 ? "none" : result.straight;
    result.right = edge.m_CarLaneRightCount <= 0 ? "none" : result.right;
    result.uTurn = edge.m_CarLaneUTurnCount <= 0 ? "none" : result.uTurn;
  }
  if (type == "publicCarLane") {
    result.left = (edge.m_EdgeGroupMask.m_PublicCar.m_Left.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.left;
    result.straight = (edge.m_EdgeGroupMask.m_PublicCar.m_Straight.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.straight;
    result.right = (edge.m_EdgeGroupMask.m_PublicCar.m_Right.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.right;
    result.uTurn = (edge.m_EdgeGroupMask.m_PublicCar.m_UTurn.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.uTurn;
    result.left = (edge.m_EdgeGroupMask.m_PublicCar.m_Left.m_YieldGroupMask & (1 << index)) != 0 ? "yield" : result.left;
    result.straight = (edge.m_EdgeGroupMask.m_PublicCar.m_Straight.m_YieldGroupMask & (1 << index)) != 0 ? "yield" : result.straight;
    result.right = (edge.m_EdgeGroupMask.m_PublicCar.m_Right.m_YieldGroupMask & (1 << index)) != 0 ? "yield" : result.right;
    result.uTurn = (edge.m_EdgeGroupMask.m_PublicCar.m_UTurn.m_YieldGroupMask & (1 << index)) != 0 ? "yield" : result.uTurn;
    result.left = edge.m_PublicCarLaneLeftCount <= 0 ? "none" : result.left;
    result.straight = edge.m_PublicCarLaneStraightCount <= 0 ? "none" : result.straight;
    result.right = edge.m_PublicCarLaneRightCount <= 0 ? "none" : result.right;
    result.uTurn = edge.m_PublicCarLaneUTurnCount <= 0 ? "none" : result.uTurn;
  }
  if (type == "trackLane") {
    result.left = (edge.m_EdgeGroupMask.m_Track.m_Left.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.left;
    result.straight = (edge.m_EdgeGroupMask.m_Track.m_Straight.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.straight;
    result.right = (edge.m_EdgeGroupMask.m_Track.m_Right.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.right;
    result.left = (edge.m_EdgeGroupMask.m_Track.m_Left.m_YieldGroupMask & (1 << index)) != 0 ? "yield" : result.left;
    result.straight = (edge.m_EdgeGroupMask.m_Track.m_Straight.m_YieldGroupMask & (1 << index)) != 0 ? "yield" : result.straight;
    result.right = (edge.m_EdgeGroupMask.m_Track.m_Right.m_YieldGroupMask & (1 << index)) != 0 ? "yield" : result.right;
    result.left = edge.m_TrackLaneLeftCount <= 0 ? "none" : result.left;
    result.straight = edge.m_TrackLaneStraightCount <= 0 ? "none" : result.straight;
    result.right = edge.m_TrackLaneRightCount <= 0 ? "none" : result.right;
    result.uTurn = "none";
  }
  if (type == "pedestrianLaneStopLine") {
    result.all = (edge.m_EdgeGroupMask.m_PedestrianStopLine.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.all;
  }
  if (type == "pedestrianLaneNonStopLine") {
    result.all = (edge.m_EdgeGroupMask.m_PedestrianNonStopLine.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.all;
  }
  // V126: Bicycle support - single signal per approach (cyclists can go any direction when green)
  if (type == "bicycleLane" && edge.m_EdgeGroupMask.m_Bicycle) {
    result.all = (edge.m_EdgeGroupMask.m_Bicycle.m_GoGroupMask & (1 << index)) != 0 ? "go" : result.all;
  }
  return result;
}

function SetBit(input: number, index: number, value: number) {
    return ((input & (~(1 << index))) | (value << index));
}

// V421.10: position entfernt - wird via positionRegistry direkt aktualisiert
export default function EdgePanel(props: {data: EdgeInfo, index: number}) {
  const clickHandler = useCallback((index: number, type: CustomPhaseLaneType, direction: CustomPhaseLaneDirection, currentSignal: CustomPhaseSignalState) => {
    let newSignal = currentSignal == "stop" ? "go" : (currentSignal == "go" ? "yield" : "stop");
    const newGroupMask: EdgeGroupMask = JSON.parse(JSON.stringify(props.data.m_EdgeGroupMask));
    if (type == "carLane") {
      if (direction == "left") {
        newGroupMask.m_Car.m_Left.m_GoGroupMask = SetBit(newGroupMask.m_Car.m_Left.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
        newGroupMask.m_Car.m_Left.m_YieldGroupMask = SetBit(newGroupMask.m_Car.m_Left.m_YieldGroupMask, index, newSignal == "yield" ? 1 : 0);
      }
      if (direction == "straight") {
        newGroupMask.m_Car.m_Straight.m_GoGroupMask = SetBit(newGroupMask.m_Car.m_Straight.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
        newGroupMask.m_Car.m_Straight.m_YieldGroupMask = SetBit(newGroupMask.m_Car.m_Straight.m_YieldGroupMask, index, newSignal == "yield" ? 1 : 0);
      }
      if (direction == "right") {
        newGroupMask.m_Car.m_Right.m_GoGroupMask = SetBit(newGroupMask.m_Car.m_Right.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
        newGroupMask.m_Car.m_Right.m_YieldGroupMask = SetBit(newGroupMask.m_Car.m_Right.m_YieldGroupMask, index, newSignal == "yield" ? 1 : 0);
      }
      if (direction == "uTurn") {
        newGroupMask.m_Car.m_UTurn.m_GoGroupMask = SetBit(newGroupMask.m_Car.m_UTurn.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
        newGroupMask.m_Car.m_UTurn.m_YieldGroupMask = SetBit(newGroupMask.m_Car.m_UTurn.m_YieldGroupMask, index, newSignal == "yield" ? 1 : 0);
      }
    }
    if (type == "publicCarLane") {
      if (direction == "left") {
        newGroupMask.m_PublicCar.m_Left.m_GoGroupMask = SetBit(newGroupMask.m_PublicCar.m_Left.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
        newGroupMask.m_PublicCar.m_Left.m_YieldGroupMask = SetBit(newGroupMask.m_PublicCar.m_Left.m_YieldGroupMask, index, newSignal == "yield" ? 1 : 0);
      }
      if (direction == "straight") {
        newGroupMask.m_PublicCar.m_Straight.m_GoGroupMask = SetBit(newGroupMask.m_PublicCar.m_Straight.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
        newGroupMask.m_PublicCar.m_Straight.m_YieldGroupMask = SetBit(newGroupMask.m_PublicCar.m_Straight.m_YieldGroupMask, index, newSignal == "yield" ? 1 : 0);
      }
      if (direction == "right") {
        newGroupMask.m_PublicCar.m_Right.m_GoGroupMask = SetBit(newGroupMask.m_PublicCar.m_Right.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
        newGroupMask.m_PublicCar.m_Right.m_YieldGroupMask = SetBit(newGroupMask.m_PublicCar.m_Right.m_YieldGroupMask, index, newSignal == "yield" ? 1 : 0);
      }
      if (direction == "uTurn") {
        newGroupMask.m_PublicCar.m_UTurn.m_GoGroupMask = SetBit(newGroupMask.m_PublicCar.m_UTurn.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
        newGroupMask.m_PublicCar.m_UTurn.m_YieldGroupMask = SetBit(newGroupMask.m_PublicCar.m_UTurn.m_YieldGroupMask, index, newSignal == "yield" ? 1 : 0);
      }
    }
    if (type == "trackLane") {
      newSignal = currentSignal == "stop" ? "go" : "stop";
      if (direction == "left") {
        newGroupMask.m_Track.m_Left.m_GoGroupMask = SetBit(newGroupMask.m_Track.m_Left.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
        newGroupMask.m_Track.m_Left.m_YieldGroupMask = SetBit(newGroupMask.m_Track.m_Left.m_YieldGroupMask, index, newSignal == "yield" ? 1 : 0);
      }
      if (direction == "straight") {
        newGroupMask.m_Track.m_Straight.m_GoGroupMask = SetBit(newGroupMask.m_Track.m_Straight.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
        newGroupMask.m_Track.m_Straight.m_YieldGroupMask = SetBit(newGroupMask.m_Track.m_Straight.m_YieldGroupMask, index, newSignal == "yield" ? 1 : 0);
      }
      if (direction == "right") {
        newGroupMask.m_Track.m_Right.m_GoGroupMask = SetBit(newGroupMask.m_Track.m_Right.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
        newGroupMask.m_Track.m_Right.m_YieldGroupMask = SetBit(newGroupMask.m_Track.m_Right.m_YieldGroupMask, index, newSignal == "yield" ? 1 : 0);
      }
    }
    if (type == "pedestrianLaneStopLine") {
      newSignal = currentSignal == "stop" ? "go" : "stop";
      newGroupMask.m_PedestrianStopLine.m_GoGroupMask = SetBit(newGroupMask.m_PedestrianStopLine.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
    }
    if (type == "pedestrianLaneNonStopLine") {
      newSignal = currentSignal == "stop" ? "go" : "stop";
      newGroupMask.m_PedestrianNonStopLine.m_GoGroupMask = SetBit(newGroupMask.m_PedestrianNonStopLine.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
    }
    // V126: Bicycle support - single signal per approach
    if (type == "bicycleLane" && newGroupMask.m_Bicycle) {
      newSignal = currentSignal == "stop" ? "go" : "stop";
      newGroupMask.m_Bicycle.m_GoGroupMask = SetBit(newGroupMask.m_Bicycle.m_GoGroupMask, index, newSignal != "stop" ? 1 : 0);
    }
    call("C2VM.TLE", "CallUpdateEdgeGroupMask", JSON.stringify([newGroupMask]));
  }, [props.data.m_EdgeGroupMask]);

  const unlinkHandler = useCallback(() => {
    const newGroupMask: EdgeGroupMask = JSON.parse(JSON.stringify(props.data.m_EdgeGroupMask));
    newGroupMask.m_Options |= EdgeGroupMaskOptions.PerLaneSignal;
    call("C2VM.TLE", "CallUpdateEdgeGroupMask", JSON.stringify([newGroupMask]));
  }, [props.data.m_EdgeGroupMask]);

  const cityConfiguration = useContext(CityConfigurationContext);
  const carLaneCount = props.data.m_CarLaneLeftCount + props.data.m_CarLaneStraightCount + props.data.m_CarLaneRightCount + props.data.m_CarLaneUTurnCount;
  const publicCarLaneCount = props.data.m_PublicCarLaneLeftCount + props.data.m_PublicCarLaneStraightCount + props.data.m_PublicCarLaneRightCount + props.data.m_PublicCarLaneUTurnCount;
  const trackLaneCount = props.data.m_TrackLaneLeftCount + props.data.m_TrackLaneStraightCount + props.data.m_TrackLaneRightCount;
  // V134: Bicycle UI disabled - CS2 does NOT support separate bicycle signals!
  // =====================================================================
  // The game explicitly skips SecondaryLanes in traffic light processing
  // (PatchedTrafficLightInitializationSystem.cs line 419).
  // Bicycles automatically follow car signals - this is hardcoded in CS2.
  //
  // Backend (m_Bicycle in EdgeGroupMask) is kept for future compatibility
  // if Colossal Order ever adds bicycle signal support.
  //
  // To re-enable bicycle UI in future:
  // const bicycleLaneCount = props.data.m_BicycleLaneCount ?? 0;
  // =====================================================================
  const bicycleLaneCount = 0;
  const containerRef = useRef(null);

  // V421.10: Registriere Panel für direkte Position-Updates via positionRegistry
  useEffect(() => {
    const key = props.data.m_Position.key;
    if (containerRef.current) {
      registerPanel(key, containerRef.current);
    }
    return () => {
      unregisterPanel(key);
    };
  }, [props.data.m_Position.key]);

  if (carLaneCount + publicCarLaneCount + trackLaneCount + bicycleLaneCount + props.data.m_PedestrianLaneStopLineCount + props.data.m_PedestrianLaneNonStopLineCount <= 0) {
    return <></>;
  }

  return (
    <Container ref={containerRef}>
      <Content>
        <LaneContainer>
          {carLaneCount > 0 && <>
            <Column>
              <Lane
                data={GetCustomPhaseLane(props.data, props.index, "carLane")}
                index={props.index}
                showIcon={true}
                onClick={clickHandler}
              />
            </Column>
            {publicCarLaneCount + trackLaneCount + props.data.m_PedestrianLaneStopLineCount + props.data.m_PedestrianLaneNonStopLineCount > 0 && <Divider />}
          </>}
          {publicCarLaneCount > 0 && <>
            <Column>
              <Lane
                data={GetCustomPhaseLane(props.data, props.index, "publicCarLane")}
                index={props.index}
                showIcon={true}
                onClick={clickHandler}
              />
            </Column>
            {trackLaneCount + props.data.m_PedestrianLaneStopLineCount + props.data.m_PedestrianLaneNonStopLineCount > 0 && <Divider />}
          </>}
          {trackLaneCount > 0 && <>
            <Column>
              <Lane
                data={GetCustomPhaseLane(props.data, props.index, "trackLane")}
                index={props.index}
                showIcon={true}
                onClick={clickHandler}
              />
            </Column>
            {bicycleLaneCount + props.data.m_PedestrianLaneStopLineCount + props.data.m_PedestrianLaneNonStopLineCount > 0 && <Divider />}
          </>}
          {/* V126: Bicycle support - single signal per approach */}
          {bicycleLaneCount > 0 && <>
            <Column>
              <Lane
                data={GetCustomPhaseLane(props.data, props.index, "bicycleLane")}
                index={props.index}
                showIcon={true}
                onClick={clickHandler}
              />
            </Column>
            {props.data.m_PedestrianLaneStopLineCount + props.data.m_PedestrianLaneNonStopLineCount > 0 && <Divider />}
          </>}
          {cityConfiguration.leftHandTraffic && <>
            {props.data.m_PedestrianLaneStopLineCount > 0 && <>
              <Column>
                <Lane
                  data={GetCustomPhaseLane(props.data, props.index, "pedestrianLaneStopLine")}
                  index={props.index}
                  showIcon={true}
                  onClick={clickHandler}
                />
              </Column>
              {props.data.m_PedestrianLaneNonStopLineCount > 0 && <Divider />}
            </>}
            {props.data.m_PedestrianLaneNonStopLineCount > 0 && <>
              <Column>
                <Lane
                  data={GetCustomPhaseLane(props.data, props.index, "pedestrianLaneNonStopLine")}
                  index={props.index}
                  showIcon={true}
                  onClick={clickHandler}
                />
              </Column>
            </>}
          </>}
          {!cityConfiguration.leftHandTraffic && <>
            {props.data.m_PedestrianLaneNonStopLineCount > 0 && <>
              <Column>
                <Lane
                  data={GetCustomPhaseLane(props.data, props.index, "pedestrianLaneNonStopLine")}
                  index={props.index}
                  showIcon={true}
                  onClick={clickHandler}
                />
              </Column>
              {props.data.m_PedestrianLaneStopLineCount > 0 && <Divider />}
            </>}
            {props.data.m_PedestrianLaneStopLineCount > 0 && <>
              <Column>
                <Lane
                  data={GetCustomPhaseLane(props.data, props.index, "pedestrianLaneStopLine")}
                  index={props.index}
                  showIcon={true}
                  onClick={clickHandler}
                />
              </Column>
            </>}
          </>}
        </LaneContainer>
        <HorizontalDivider />
        <IconContainer><LinkVariantOff style={IconStyle} onClick={unlinkHandler} /></IconContainer>
      </Content>
    </Container>
  );
}