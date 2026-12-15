/**
 * Shared CSS for the chart parts. Every color comes from the theme: the mark is the theme's accent
 * (--chart-mark, defaulting to the button color), text uses the text tokens, never the mark color.
 */
export const CHART_TOKENS = `
  :host {
    --chart-mark: var(--app-button-background, #d97745);
    --chart-track: color-mix(in srgb, var(--chart-mark) 18%, transparent);
    --chart-grid: color-mix(in srgb, var(--app-text, #333) 18%, transparent);
    --chart-text: var(--app-text, #333);
    --chart-text-secondary: var(--text-secondary, color-mix(in srgb, var(--app-text, #333) 65%, transparent));
    display: block;
    font-variant-numeric: tabular-nums;
  }
  .sr-only { position: absolute; width: 1px; height: 1px; margin: -1px; padding: 0; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; border: 0; }
`;
