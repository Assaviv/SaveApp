import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { CHART_TOKENS } from './chart-tokens';

export interface ColumnItem {
  /** The x-axis label (e.g. "14 Dec"). */
  label: string;
  value: number;
  /** Tooltip and table text for the column; defaults to the label. */
  title?: string;
}

/**
 * Vertical columns on one baseline (e.g. cards per week). Single series, no legend. Only the tallest and the last
 * column print their value on the cap; every column shows its value on hover or focus, and a hidden table
 * carries all of them for screen readers.
 */
@Component({
  selector: 'save-app-column-chart',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <figure class="chart">
      <div class="plot" aria-hidden="true">
        @for (col of columns(); track col.item.label + $index) {
          <div class="slot" tabindex="-1" [title]="col.tooltip">
            <div class="column" [style.height.%]="col.percent">
              @if (col.labeled) {
                <span class="cap">{{ col.item.value }}</span>
              }
            </div>
            <span class="tip">{{ col.tooltip }}</span>
          </div>
        }
      </div>
      <div class="axis" aria-hidden="true">
        @for (col of columns(); track col.item.label + $index) {
          <span class="tick">{{ col.showLabel ? col.item.label : '' }}</span>
        }
      </div>
      <table class="sr-only">
        @if (ariaLabel()) {
          <caption>{{ ariaLabel() }}</caption>
        }
        <tbody>
          @for (col of columns(); track col.item.label + $index) {
            <tr><th scope="row">{{ col.item.title ?? col.item.label }}</th><td>{{ col.item.value }}</td></tr>
          }
        </tbody>
      </table>
    </figure>
  `,
  styles: [
    CHART_TOKENS,
    `
      .chart { position: relative; margin: 0; }
      .plot {
        display: flex; align-items: flex-end; gap: 2px; height: var(--chart-height, 7.5rem); padding-top: 1.1rem;
        border-bottom: 1px solid var(--chart-grid);
      }
      .slot { position: relative; display: flex; flex: 1 1 0; align-items: flex-end; justify-content: center; min-width: 0; height: 100%; outline: none; }
      .column { position: relative; width: min(100%, 24px); border-radius: 4px 4px 0 0; background: var(--chart-mark); }
      .slot:hover .column { filter: brightness(1.1); }
      .cap {
        position: absolute; bottom: 100%; left: 50%; transform: translateX(-50%); padding-bottom: 2px;
        color: var(--chart-text); font-size: 0.72rem; white-space: nowrap;
      }
      .tip {
        position: absolute; bottom: calc(100% + 0.2rem); left: 50%; z-index: 1; display: none; transform: translateX(-50%);
        padding: 0.2rem 0.45rem; border-radius: 0.35rem; background: var(--app-surface, #fff); color: var(--chart-text);
        box-shadow: 0 2px 8px rgb(0 0 0 / 18%); font-size: 0.72rem; white-space: nowrap; pointer-events: none;
      }
      .slot:first-child .tip { left: 0; transform: none; }
      .slot:last-child .tip { right: 0; left: auto; transform: none; }
      .slot:hover .tip, .slot:focus .tip { display: block; }
      .axis { display: flex; gap: 2px; margin-top: 0.3rem; }
      .tick { flex: 1 1 0; min-width: 0; overflow: visible; color: var(--chart-text-secondary); font-size: 0.68rem; text-align: center; white-space: nowrap; }
      /* Edge labels are wider than their slot: anchor them inward so they never stick out of the chart
         (flex end alignment overflows to the left, which text-align: right doesn't). */
      .tick:first-child { text-align: left; }
      .tick:last-child { display: flex; justify-content: flex-end; }
    `,
  ],
})
export class ColumnChartComponent {
  readonly items = input.required<readonly ColumnItem[]>();
  /** Every n-th x label is shown (plus the last). */
  readonly labelEvery = input(4);
  readonly ariaLabel = input('');

  protected readonly columns = computed(() => {
    const items = this.items();
    const max = Math.max(0, ...items.map((i) => i.value));
    const maxIndex = items.findIndex((i) => i.value === max);
    const last = items.length - 1;
    const every = Math.max(1, this.labelEvery());
    return items.map((item, i) => ({
      item,
      percent: max > 0 ? (item.value / max) * 100 : 0,
      // Selective labels: the peak and the latest value.
      labeled: item.value > 0 && (i === maxIndex || i === last),
      showLabel: i === last || (i % every === 0 && last - i >= every / 2),
      tooltip: `${item.title ?? item.label}: ${item.value}`,
    }));
  });
}
