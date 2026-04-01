import { useContext, useEffect, useState, CSSProperties } from 'react';
// V419.31d: Hybrid-Ansatz wie Depot Zones
import styled from 'styled-components';

import { LocaleContext } from '@/context';
import { getString } from '@/localisations';
import { engineCall } from '@/engine';

import Title from './items/title';
import Message from './items/message';
import Divider from './items/divider';
import Range from './items/range';
import Row from './items/row';
import Notification from './items/notification';
import TrafficHistoryChart from './TrafficHistoryChart';

import Button from '@/components/common/button';
import Radio from '@/components/common/radio';
import Dropdown from '@/components/common/dropdown';
import Scrollable from '@/components/common/scrollable';
import Tooltip from '@/components/common/tooltip';

// Green Wave Button - Active state (Eigene Phase selected) - Werder Bremen Green!
// V255: Improved visibility - stronger colors, thicker border
const GreenWaveButton = styled.div`
  padding: 10rem 14rem;
  color: rgba(255, 255, 255, 1);
  background: rgba(30, 144, 83, 0.85);
  border: 2rem solid rgba(60, 200, 120, 0.9);
  width: 100%;
  text-align: center;
  font-weight: 600;
  font-size: 14rem;
  cursor: pointer;
  letter-spacing: 0.5rem;

  &:hover {
    background: rgba(40, 170, 95, 0.95);
    border-color: rgba(100, 230, 150, 1);
  }

  &:active {
    background: rgba(25, 120, 70, 0.9);
  }
`;

// V138: Traffic Summary Box - full width, improved styling
// V255: Enhanced visibility - stronger background, clearer border
const TrafficSummaryBox = styled.div`
  display: flex;
  flex-direction: column;
  padding: 14rem 16rem;
  margin: 8rem 0 12rem 0;
  background: rgba(25, 45, 65, 0.92);
  border: 2rem solid rgba(80, 150, 220, 0.5);
  width: 100%;
  box-sizing: border-box;

  & > *:not(:last-child) {
    margin-bottom: 8rem;
  }
`;

const TrafficSummaryStats = styled.div`
  display: flex;
  flex-direction: column;

  & > *:not(:last-child) {
    margin-bottom: 6rem;
  }
`;

// V138: Container for value + info icon
const StatValueWithInfo = styled.div`
  display: flex;
  align-items: center;

  & > *:not(:last-child) {
    margin-right: 6rem;
  }
`;

// V138: Info icon - color indicates data quality
// V161: Added margin-left for spacing from value
// V253: COHTML-SAFE - removed transition
const InfoIcon = styled.span<{ $hasData: boolean }>`
  font-size: 10rem;
  color: ${props => props.$hasData ? 'rgba(100, 200, 255, 0.7)' : 'rgba(255, 200, 100, 0.7)'};
  cursor: help;
  margin-left: 6rem;

  &:hover {
    color: ${props => props.$hasData ? 'rgba(100, 200, 255, 1)' : 'rgba(255, 200, 100, 1)'};
  }
`;

// V255: Enhanced TrafficFlowIndicator - stronger colors, better contrast
const TrafficFlowIndicator = styled.div<{ $status: string }>`
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 8rem 12rem;
  margin-top: 6rem;
  font-size: 12rem;
  font-weight: 600;
  background: ${props => {
    switch (props.$status) {
      case 'high': return 'rgba(200, 60, 60, 0.35)';
      case 'medium': return 'rgba(200, 160, 40, 0.35)';
      default: return 'rgba(60, 160, 80, 0.35)';
    }
  }};
  border: 2rem solid ${props => {
    switch (props.$status) {
      case 'high': return 'rgba(255, 100, 100, 0.6)';
      case 'medium': return 'rgba(255, 200, 80, 0.6)';
      default: return 'rgba(100, 220, 130, 0.6)';
    }
  }};
  color: ${props => {
    switch (props.$status) {
      case 'high': return 'rgba(255, 140, 140, 1)';
      case 'medium': return 'rgba(255, 230, 120, 1)';
      default: return 'rgba(140, 240, 160, 1)';
    }
  }};

  & > *:not(:last-child) {
    margin-right: 8rem;
  }
`;

// =============================================================================
// V419.31d: S OBJECT (Depot Zones Pattern)
// =============================================================================

// Merge-Helper fuer conditional styles
const m = (...styles: (CSSProperties | false | undefined)[]): CSSProperties =>
  Object.assign({}, ...styles.filter(Boolean));

const S: Record<string, CSSProperties> = {
  container: {
    width: '340rem',
    backgroundColor: 'var(--panelColorNormal)',
    backdropFilter: 'var(--panelBlur)',
    color: 'var(--textColor)',
    flex: 1,
    position: 'relative',
    padding: '16rem',
    overflow: 'visible',
  },
  label: {
    color: 'var(--textColorDim)',
    display: 'flex',
    flex: 1,
  },
  greenWaveDisplay: {
    padding: '10rem 14rem',
    color: 'rgba(255, 255, 255, 0.45)',
    background: 'rgba(50, 60, 70, 0.7)',
    border: '2rem solid rgba(100, 110, 120, 0.4)',
    width: '100%',
    textAlign: 'center',
    fontWeight: 500,
    fontSize: '14rem',
  },
  summaryRow: {
    width: '100%',
    padding: 0,
  },
  summaryHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    paddingBottom: '8rem',
    borderBottom: '1rem solid rgba(255, 255, 255, 0.15)',
  },
  summaryTitle: {
    color: 'rgba(60, 180, 110, 1)',
    fontSize: '12rem',
    fontWeight: 600,
    textTransform: 'uppercase',
    letterSpacing: '0.8rem',
  },
  summaryStat: {
    display: 'flex',
    justifyContent: 'space-between',
    alignItems: 'center',
    fontSize: '11rem',
    padding: '2rem 0',
  },
  statLabel: {
    color: 'rgba(255, 255, 255, 0.55)',
    fontWeight: 400,
  },
  statValue: {
    color: 'rgba(255, 255, 255, 0.85)',
    fontWeight: 500,
  },
  statValueHighlight: {
    color: 'rgba(100, 220, 160, 0.95)',
    fontWeight: 600,
  },
  statValueEstimate: {
    fontStyle: 'italic',
  },
  statDivider: {
    height: '1rem',
    background: 'rgba(255, 255, 255, 0.08)',
    margin: '4rem 0',
  },
  flowDotContainer: {
    width: '10rem',
    height: '10rem',
    flexShrink: 0,
  },
  optionsSection: {
    marginTop: '12rem',
    paddingTop: '12rem',
    borderTop: '1rem solid rgba(255, 255, 255, 0.1)',
  },
  optionsSectionTitle: {
    color: 'rgba(60, 180, 110, 1)',
    fontSize: '11rem',
    fontWeight: 600,
    textTransform: 'uppercase',
    letterSpacing: '0.8rem',
    marginBottom: '10rem',
  },
  optionIcon: {
    width: '24rem',
    height: '24rem',
    marginBottom: '6rem',
    color: 'rgba(255, 255, 255, 0.6)',
  },
  optionIconActive: {
    color: 'rgba(100, 220, 140, 1)',
  },
  optionLabel: {
    fontSize: '10rem',
    fontWeight: 500,
    textAlign: 'center',
    color: 'rgba(255, 255, 255, 0.6)',
  },
  optionLabelActive: {
    color: 'rgba(255, 255, 255, 0.95)',
  },
};

function FlowDot({ $status }: { $status: string }) {
  const fillColor = (() => {
    switch ($status) {
      case 'high': return 'rgba(255, 80, 80, 1)';
      case 'medium': return 'rgba(255, 200, 60, 1)';
      case 'disabled': return 'rgba(100, 100, 100, 0.6)';
      default: return 'rgba(80, 220, 120, 1)';
    }
  })();

  return (
    <div style={S.flowDotContainer}>
      <svg width="100%" height="100%" viewBox="0 0 10 10">
        <circle cx="5" cy="5" r="4" fill={fillColor} stroke="rgba(255,255,255,0.3)" strokeWidth="1" />
      </svg>
    </div>
  );
}

// =============================================================================
// V419.31c: OPTIONS ICON GRID
// =============================================================================

// Flex Grid Container - passt sich automatisch an
const OptionsGrid = styled.div`
  display: flex;
  flex-wrap: wrap;

  & > *:not(:last-child) {
    margin-right: 6rem;
    margin-bottom: 6rem;
  }
`;

// Einzelne Option Tile
const OptionTile = styled.div<{ $isActive: boolean }>`
  flex: 1 1 90rem;
  min-width: 90rem;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: 10rem 8rem;
  cursor: pointer;
  background: ${p => p.$isActive
    ? 'rgba(60, 180, 110, 0.25)'
    : 'rgba(255, 255, 255, 0.05)'};
  border: 2rem solid ${p => p.$isActive
    ? 'rgba(60, 180, 110, 0.6)'
    : 'rgba(255, 255, 255, 0.15)'};

  &:hover {
    background: ${p => p.$isActive
      ? 'rgba(60, 180, 110, 0.35)'
      : 'rgba(255, 255, 255, 0.1)'};
    border-color: ${p => p.$isActive
      ? 'rgba(60, 180, 110, 0.8)'
      : 'rgba(255, 255, 255, 0.3)'};
  }
`;

// =============================================================================
// V419.31c: OPTION ICONS (SVG)
// =============================================================================

// Icon: Abbiegen bei Rot (Pfeil nach rechts oben)
function IconTurnOnRed() {
  return (
    <svg width="100%" height="100%" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
      <path d="M9 18l6-6-6-6" />
      <path d="M15 12H3" />
    </svg>
  );
}

// Icon: Vorfahrt Gegenverkehr (zwei Pfeile gegeneinander)
function IconGiveWay() {
  return (
    <svg width="100%" height="100%" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
      <path d="M8 7l-5 5 5 5" />
      <path d="M16 7l5 5-5 5" />
      <path d="M3 12h8" />
      <path d="M13 12h8" />
    </svg>
  );
}

// Icon: Exklusive Fussgaengerphase (Fussgaenger)
function IconPedestrian() {
  return (
    <svg width="100%" height="100%" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
      <circle cx="12" cy="5" r="2" />
      <path d="M10 22v-5l-1-1v-4a1 1 0 011-1h4a1 1 0 011 1v4l-1 1v5" />
      <path d="M10 17l-2 4" />
      <path d="M14 17l2 4" />
    </svg>
  );
}

// Icon Mapping nach Label
function getOptionIcon(label: string) {
  switch (label) {
    case 'AllowTurningOnRed':
      return <IconTurnOnRed />;
    case 'GiveWayToOncomingVehicles':
      return <IconGiveWay />;
    case 'ExclusivePedestrianPhase':
      return <IconPedestrian />;
    default:
      return null;
  }
}

// Kurz-Label Mapping (fuer unter dem Icon) - nutzt Localization
function getOptionShortLabel(label: string, getStr: (locale: string, key: string) => string, loc: string): string {
  const shortKey = label + 'Short';
  const shortLabel = getStr(loc, shortKey);
  // Falls kein Short-Key existiert, nutze den vollen Label
  return shortLabel !== shortKey ? shortLabel : getStr(loc, label);
}




export default function Content(props: {items: MainPanelItem[], onOpenGreenWave?: () => void}) {
  const locale = useContext(LocaleContext);

  // V138: Auto-refresh trigger every 2 seconds
  // V162: refreshTick triggers re-render but key stays stable for tooltip persistence
  const [, setRefreshTick] = useState(0);

  // V419.31c: Sammle Checkbox-Items fuer Options Grid
  const checkboxItems = props.items.filter(item => item.itemType === 'checkbox');

  useEffect(() => {
    const interval = setInterval(() => {
      setRefreshTick(t => t + 1);
      // The state change triggers re-render, which fetches fresh data from bindings
    }, 2000);

    return () => clearInterval(interval);
  }, []);

  return (
    <div style={S.container}>
      <Scrollable style={{flex: 1}} contentStyle={{flex: 1}} trackStyle={{marginLeft: "12rem"}}>
        {props.items.map((item, idx) => {
          if (item.itemType == "title") {
            return <Row key={idx} data={item}><Title {...item} /></Row>;
          }
          if (item.itemType == "message") {
            return <Row key={idx} data={item}><Message {...item} /></Row>;
          }
          if (item.itemType == "divider") {
            return <Divider key={idx} />;
          }
          if (item.itemType == "dropdown") {
            // V167: Phase mode dropdown
            const handleDropdownSelect = (value: string) => {
              engineCall(item.engineEventName, JSON.stringify({
                key: item.key,
                value: value
              }));
            };
            return (
              <div key={idx} style={{ padding: '4rem 8rem' }}>
                <Dropdown
                  options={item.options}
                  selectedValue={item.selectedValue}
                  onSelect={handleDropdownSelect}
                  getLabel={(label: string) => getString(locale, label)}
                />
              </div>
            );
          }
          if (item.itemType == "radio") {
            return (
              <Row key={idx} data={item} hoverEffect={true}>
                <Radio {...item} />
                <span style={S.label}>{getString(locale, item.label)}</span>
              </Row>
            );
          }
          if (item.itemType == "checkbox") {
            // V419.31c: Checkboxes werden jetzt als Options Grid gerendert (siehe unten)
            return null;
          }
          if (item.itemType == "button") {
            // Special handling for Green Wave button
            if (item.label === "GreenWaveButton") {
              const isDisabled = item.value === "disabled";
              const tooltipText = isDisabled
                ? getString(locale, "GreenWaveTooltipDisabled")
                : getString(locale, "GreenWaveTooltipActive");

              // If disabled: show fake display (no data = no onClick on Row)
              // If active: show real button with onClick
              if (isDisabled) {
                return (
                  <Row key={idx}>
                    <div style={{flex: 1}}>
                      <Tooltip position="bottom" tooltip={tooltipText}>
                        <div style={S.greenWaveDisplay}>
                          {getString(locale, item.label)}
                        </div>
                      </Tooltip>
                    </div>
                  </Row>
                );
              } else {
                return (
                  <Row key={idx} data={item}>
                    <div style={{flex: 1}}>
                      <Tooltip position="bottom" tooltip={tooltipText}>
                        <GreenWaveButton onClick={() => {
                          if (props.onOpenGreenWave) {
                            props.onOpenGreenWave();
                          }
                        }}>
                          {getString(locale, item.label)}
                        </GreenWaveButton>
                      </Tooltip>
                    </div>
                  </Row>
                );
              }
            }
            return <Row key={idx} data={item}><Button {...item} /></Row>;
          }
          if (item.itemType == "notification") {
            return <Notification key={idx} data={item} />;
          }
          if (item.itemType == "range") {
            return <Range key={idx} data={item} />;
          }
          // V138: Improved Traffic Summary Box with pulsing indicator
          if (item.itemType == "trafficSummary") {
            const flowStatusText = item.flowStatus === 'high'
              ? getString(locale, "TrafficFlowHigh")
              : item.flowStatus === 'medium'
                ? getString(locale, "TrafficFlowMedium")
                : getString(locale, "TrafficFlowLow");

            // V161: Round to nearest 10 to reduce visual "jumping"
            // e.g. 1167 → 1170, 1142 → 1140
            const roundedVPH = Math.round(item.vehiclesPerHour / 10) * 10;

            // V141: Format vehicles per hour - show "~" only if no history data yet
            // V185: Also show "~" when Custom Phase is not active (always estimate)
            const vphDisplay = (!item.isCustomPhase || !item.hasFlowData)
              ? `~${roundedVPH.toLocaleString()}`
              : roundedVPH.toLocaleString();

            // V141: Info tooltip text - different based on data availability
            // V185: Show CustomPhaseRequired when not Custom Phase
            const vphInfoText = !item.isCustomPhase
              ? getString(locale, "CustomPhaseRequiredTooltip")
              : item.hasFlowData
                ? getString(locale, "VPH_InfoRealData")
                : getString(locale, "VPH_InfoEstimate");

            // V179: Calculate Peak Hour and Max VPH from history data
            let peakHourLabel = "--:--";
            let maxVPH = 0;
            if (item.historyData && item.historyData.length > 0) {
              maxVPH = Math.round(Math.max(...item.historyData));

              // Find peak hour index and calculate time
              const peakIndex = item.historyData.indexOf(Math.max(...item.historyData));
              const currentTime = item.currentGameTime || 0;
              const SAMPLE_INTERVAL = 30 / 1440; // 30 minutes normalized
              const samplesFromNow = item.historyData.length - 1 - peakIndex;
              let peakTime = currentTime - (samplesFromNow * SAMPLE_INTERVAL);
              while (peakTime < 0) peakTime += 1;
              while (peakTime >= 1) peakTime -= 1;

              const totalMinutes = Math.round(peakTime * 24 * 60);
              const hours = Math.floor(totalMinutes / 60) % 24;
              const minutes = totalMinutes % 60;
              peakHourLabel = `${hours.toString().padStart(2, '0')}:${minutes.toString().padStart(2, '0')}`;
            }

            return (
              <div key={`traffic-${idx}`} style={S.summaryRow}>
                <TrafficSummaryBox>
                  <div style={S.summaryHeader}>
                    <span style={S.summaryTitle}>{getString(locale, "TrafficSummary")}</span>
                  </div>
                  <TrafficSummaryStats>
                    <div style={S.summaryStat}>
                      <span style={S.statLabel}>{getString(locale, "VehiclesPerHour")}</span>
                      <StatValueWithInfo>
                        <span style={m(S.statValue, S.statValueHighlight, !item.hasFlowData && S.statValueEstimate)}>
                          {vphDisplay}
                        </span>
                        <Tooltip position="bottom" tooltip={vphInfoText}>
                          <InfoIcon $hasData={item.isCustomPhase && item.hasFlowData}>ⓘ</InfoIcon>
                        </Tooltip>
                      </StatValueWithInfo>
                    </div>
                    <div style={S.summaryStat}>
                      <span style={S.statLabel}>{getString(locale, "Approaches")}</span>
                      <span style={S.statValue}>{item.approaches}</span>
                    </div>
                    <div style={S.summaryStat}>
                      <Tooltip position="bottom" tooltip={getString(locale, "IncomingLanesTooltip")}>
                        <span style={m(S.statLabel, {cursor: 'help'})}>{getString(locale, "IncomingLanes")} <span style={{marginLeft: '4rem'}}>ⓘ</span></span>
                      </Tooltip>
                      <span style={S.statValue}>{item.incomingLanes}</span>
                    </div>
                    <div style={S.statDivider} />
                    {item.isCustomPhase ? (
                      <>
                        <div style={S.summaryStat}>
                          <Tooltip position="bottom" tooltip={getString(locale, "OccupiedLanesTooltip")}>
                            <span style={m(S.statLabel, {cursor: 'help'})}>{getString(locale, "OccupiedLanes")} <span style={{marginLeft: '4rem'}}>ⓘ</span></span>
                          </Tooltip>
                          <span style={S.statValue}>{item.occupiedLanes} / {item.incomingLanes}</span>
                        </div>
                        <div style={S.summaryStat}>
                          <span style={S.statLabel}>{getString(locale, "OccupiedPedestrianLanes")}</span>
                          <span style={S.statValue}>{item.occupiedPedestrianLanes}</span>
                        </div>
                      </>
                    ) : (
                      <div style={S.summaryStat}>
                        <Tooltip position="bottom" tooltip={getString(locale, "CustomPhaseRequiredTooltip")}>
                          <span style={m(S.statLabel, {cursor: 'help', opacity: 0.5})}>{getString(locale, "OccupiedLanes")} <span style={{marginLeft: '4rem'}}>ⓘ</span></span>
                        </Tooltip>
                        <span style={m(S.statValue, {opacity: 0.5})}>---</span>
                      </div>
                    )}
                    {/* V179: New stats - Waiting Vehicles, Peak Hour, Max VPH */}
                    {item.isCustomPhase && (
                      <>
                        <div style={S.statDivider} />
                        <div style={S.summaryStat}>
                          <Tooltip position="bottom" tooltip={getString(locale, "WaitingVehiclesTooltip")}>
                            <span style={m(S.statLabel, {cursor: 'help'})}>{getString(locale, "WaitingVehicles")} <span style={{marginLeft: '4rem'}}>ⓘ</span></span>
                          </Tooltip>
                          <span style={m(S.statValue, S.statValueHighlight)}>{item.waitingVehicles || 0}</span>
                        </div>
                        <div style={S.summaryStat}>
                          <Tooltip position="bottom" tooltip={getString(locale, "PeakHourTooltip")}>
                            <span style={m(S.statLabel, {cursor: 'help'})}>{getString(locale, "PeakHour")} <span style={{marginLeft: '4rem'}}>ⓘ</span></span>
                          </Tooltip>
                          <span style={S.statValue}>{peakHourLabel}</span>
                        </div>
                        <div style={S.summaryStat}>
                          <Tooltip position="bottom" tooltip={getString(locale, "MaxVPHTooltip")}>
                            <span style={m(S.statLabel, {cursor: 'help'})}>{getString(locale, "MaxVPH")} <span style={{marginLeft: '4rem'}}>ⓘ</span></span>
                          </Tooltip>
                          <span style={S.statValue}>{maxVPH > 0 ? maxVPH.toLocaleString() : '--'}</span>
                        </div>
                      </>
                    )}
                  </TrafficSummaryStats>
                  {item.isCustomPhase ? (
                    <TrafficFlowIndicator $status={item.flowStatus}>
                      <FlowDot $status={item.flowStatus} />
                      <span style={{marginLeft: '4rem'}}>{flowStatusText}</span>
                    </TrafficFlowIndicator>
                  ) : (
                    <Tooltip position="bottom" tooltip={getString(locale, "CustomPhaseRequiredTooltip")}>
                      <TrafficFlowIndicator $status="disabled" style={{opacity: 0.5, cursor: 'help'}}>
                        <FlowDot $status="disabled" />
                        <span style={{marginLeft: '4rem'}}>---</span>
                      </TrafficFlowIndicator>
                    </Tooltip>
                  )}
                  {/* V148: Traffic History Chart with live projection */}
                  {/* V148: Traffic History Chart with live projection */}
                  <TrafficHistoryChart
                    data={item.historyData || []}
                    currentValue={item.currentVPH || item.vehiclesPerHour}
                    isEnabled={item.isCustomPhase}
                  />
                </TrafficSummaryBox>
              </div>
            );
          }
          return <></>;
        })}

        {/* V419.31c: Options Icon Grid */}
        {checkboxItems.length > 0 && (
          <div style={S.optionsSection}>
            <div style={S.optionsSectionTitle}>
              {getString(locale, 'Options')}
            </div>
            <OptionsGrid>
              {checkboxItems.map((item, idx) => {
                const cb = item as any;
                return (
                  <Tooltip key={idx} position="bottom" tooltip={getString(locale, cb.label)}>
                    <OptionTile
                      $isActive={cb.isChecked}
                      onClick={() => {
                        if (cb.engineEventName) {
                          engineCall(cb.engineEventName, JSON.stringify(cb));
                        }
                      }}
                    >
                      <div style={m(S.optionIcon, cb.isChecked && S.optionIconActive)}>
                        {getOptionIcon(cb.label)}
                      </div>
                      <span style={m(S.optionLabel, cb.isChecked && S.optionLabelActive)}>
                        {getOptionShortLabel(cb.label, getString, locale)}
                      </span>
                    </OptionTile>
                  </Tooltip>
                );
              })}
            </OptionsGrid>
          </div>
        )}
      </Scrollable>
    </div>
  );
}
