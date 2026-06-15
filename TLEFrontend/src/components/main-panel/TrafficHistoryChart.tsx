/**
 * TrafficHistoryChart.tsx - V419.31a
 *
 * Wiederverwendbare Chart-Komponente fuer Zeitreihen-Visualisierung.
 * Urspruenglich aus content.tsx extrahiert.
 *
 * Features:
 * - SVG Polyline Chart (Cohtml-safe: kein linearGradient, keine Mouse Events)
 * - Automatische Y-Achsen-Skalierung
 * - Live-Wert-Indikator (Punkt am Ende)
 * - Disabled-State fuer inaktive Phasen
 *
 * Cohtml Constraints:
 * - Kein gap -> margin auf Children
 * - border-radius: 0
 * - Keine Emojis
 * - flex: 1 1 0% + min-width: 0 (Depot Zones Konvention)
 */

import styled from 'styled-components';

// =============================================================================
// TYPES
// =============================================================================

export interface TrafficHistoryChartProps {
  /** Historical data points (oldest first) */
  data: number[];

  /** Current live value (shown as dot at the end) */
  currentValue: number;

  /** Whether the chart is active/enabled */
  isEnabled?: boolean;

  /** Chart title (default: "24h Trend (Fz/h)") */
  title?: string;

  /** Line color (default: teal) */
  color?: string;

  /** X-axis labels [start, middle, end] (default: ["-24h", "-12h", "jetzt"]) */
  xLabels?: [string, string, string];

  /** Unit suffix for Y-axis (default: none) */
  unit?: string;
}

// =============================================================================
// STYLED COMPONENTS (Cohtml-safe)
// =============================================================================

const Container = styled.div<{ $disabled?: boolean }>`
  width: 100%;
  margin-top: 8rem;
  padding: 8rem;
  background: rgba(0, 0, 0, 0.15);
  border: 1rem solid rgba(100, 180, 255, 0.15);
  /* V419.31a: border-radius entfernt (Cohtml-inkompatibel) */
  opacity: ${props => props.$disabled ? 0.4 : 1};
`;

const ChartTitle = styled.div`
  font-size: 10rem;
  color: rgba(160, 200, 240, 0.7);
  margin-bottom: 6rem;
  display: flex;
  align-items: center;
  font-weight: 500;

  & > *:not(:last-child) {
    margin-right: 4rem;
  }
`;

const ChartWrapper = styled.div`
  display: flex;
  flex: 1 1 0%;
  min-width: 0;
  width: 100%;
  height: 50rem;
`;

const YAxisLabels = styled.div`
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  padding-right: 6rem;
  font-size: 9rem;
  color: rgba(255, 255, 255, 0.5);
  text-align: right;
  min-width: 32rem;
`;

const ChartArea = styled.div`
  flex: 1 1 0%;
  min-width: 0;
  position: relative;
`;

const XAxisLabels = styled.div`
  display: flex;
  flex-shrink: 0;
  justify-content: space-between;
  padding-left: 38rem;
  padding-top: 4rem;
  font-size: 10rem;
  color: rgba(255, 255, 255, 0.6);
`;

// =============================================================================
// CONSTANTS
// =============================================================================

const DEFAULT_COLOR = 'rgba(100, 210, 160, 0.9)';
const DEFAULT_TITLE = '24h Trend (Fz/h)';
const DEFAULT_X_LABELS: [string, string, string] = ['-24h', '-12h', 'jetzt'];

// Chart dimensions (fixed for consistent rendering)
const CHART_WIDTH = 280;
const CHART_HEIGHT = 50;
const CHART_PADDING = 4;

// =============================================================================
// HELPER FUNCTIONS
// =============================================================================

/**
 * Sanitize data array - filter out NaN, undefined, null, and negative values
 */
function sanitizeData(data: number[] | null | undefined): number[] {
  if (!data || !Array.isArray(data)) return [];
  return data.filter(v => typeof v === 'number' && !isNaN(v) && isFinite(v) && v >= 0);
}

/**
 * Calculate chart max value with 20% headroom, rounded to nearest 100
 */
function calculateChartMax(values: number[]): number {
  if (values.length === 0) return 100;
  const maxVal = Math.max(...values, 100);
  const withHeadroom = maxVal * 1.2;
  return Math.ceil(withHeadroom / 100) * 100 || 100;
}

/**
 * Generate SVG polyline points string
 */
function generatePolylinePoints(
  data: number[],
  chartMax: number,
  width: number,
  height: number,
  padding: number
): string {
  if (data.length === 0) return '';

  const effectiveWidth = width - padding * 2;
  const effectiveHeight = height - padding * 2;
  const divisor = Math.max(data.length - 1, 1); // Prevent division by zero

  return data.map((value, index) => {
    const x = padding + (index / divisor) * effectiveWidth;
    const y = padding + effectiveHeight - (value / chartMax) * effectiveHeight;
    return `${x},${y}`;
  }).join(' ');
}

// =============================================================================
// COMPONENT
// =============================================================================

export default function TrafficHistoryChart({
  data,
  currentValue,
  isEnabled = true,
  title = DEFAULT_TITLE,
  color = DEFAULT_COLOR,
  xLabels = DEFAULT_X_LABELS,
  unit = '',
}: TrafficHistoryChartProps) {
  // Sanitize inputs
  const sanitizedData = sanitizeData(data);
  const safeCurrentValue = (typeof currentValue === 'number' && !isNaN(currentValue) && isFinite(currentValue))
    ? Math.max(0, currentValue)
    : 0;

  // Combine historical data with current value for display
  const displayData = sanitizedData.length > 0
    ? [...sanitizedData, safeCurrentValue]
    : (safeCurrentValue > 0 ? [safeCurrentValue] : []);

  const hasData = displayData.length > 0;

  // Calculate Y-axis scale
  const chartMax = calculateChartMax(displayData);

  // Generate polyline points
  const points = generatePolylinePoints(
    displayData,
    chartMax,
    CHART_WIDTH,
    CHART_HEIGHT,
    CHART_PADDING
  );

  // Calculate current value dot position
  const currentY = hasData
    ? CHART_PADDING + (CHART_HEIGHT - CHART_PADDING * 2) - (safeCurrentValue / chartMax) * (CHART_HEIGHT - CHART_PADDING * 2)
    : CHART_HEIGHT / 2;

  // Y-axis label formatting (k-Suffix fuer grosse Zahlen, unit-Support)
  const formatYLabel = (value: number): string => {
    const formatted = value >= 1000 ? `${(value / 1000).toFixed(1)}k` : String(value);
    return unit ? `${formatted}${unit}` : formatted;
  };

  return (
    <Container $disabled={!isEnabled}>
      <ChartTitle>{title}</ChartTitle>
      <ChartWrapper>
        <YAxisLabels>
          <span>{formatYLabel(chartMax)}</span>
          <span>{formatYLabel(Math.round(chartMax / 2))}</span>
          <span>0</span>
        </YAxisLabels>
        <ChartArea>
          <svg
            width="100%"
            height={CHART_HEIGHT}
            viewBox={`0 0 ${CHART_WIDTH} ${CHART_HEIGHT}`}
            preserveAspectRatio="none"
          >
            {/* Grid lines */}
            <line
              x1={CHART_PADDING} y1={CHART_PADDING}
              x2={CHART_WIDTH - CHART_PADDING} y2={CHART_PADDING}
              stroke="rgba(255,255,255,0.08)" strokeWidth="0.5"
            />
            <line
              x1={CHART_PADDING} y1={CHART_HEIGHT / 2}
              x2={CHART_WIDTH - CHART_PADDING} y2={CHART_HEIGHT / 2}
              stroke="rgba(255,255,255,0.08)" strokeWidth="0.5"
            />
            <line
              x1={CHART_PADDING} y1={CHART_HEIGHT - CHART_PADDING}
              x2={CHART_WIDTH - CHART_PADDING} y2={CHART_HEIGHT - CHART_PADDING}
              stroke="rgba(255,255,255,0.08)" strokeWidth="0.5"
            />

            {/* Data line */}
            {hasData && points && (
              <polyline
                points={points}
                fill="none"
                stroke={color}
                strokeWidth="1.5"
              />
            )}

            {/* V426: Current value indicator (square — circles get distorted by preserveAspectRatio="none") */}
            {hasData && (
              <rect
                x={CHART_WIDTH - CHART_PADDING - 3}
                y={currentY - 3}
                width="6"
                height="6"
                fill={color}
              />
            )}
          </svg>
        </ChartArea>
      </ChartWrapper>
      <XAxisLabels>
        <span>{xLabels[0]}</span>
        <span>{xLabels[1]}</span>
        <span>{xLabels[2]}</span>
      </XAxisLabels>
    </Container>
  );
}
