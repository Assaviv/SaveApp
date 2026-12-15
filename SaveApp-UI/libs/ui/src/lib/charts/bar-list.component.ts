import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { CHART_TOKENS } from './chart-tokens';

export interface BarItem {
  /** Tracks the row; defaults to the label. */
  id?: string;
  label: string;
  value: number;
  /** Shown at the bar's tip instead of the value (one number, e.g. "12"). */
  display?: string;
  /** Extra detail for the hover tooltip. */
  hint?: string;
}

/**
 * Horizontal bars, one per item, each with its label and its value at the tip. Single series: one mark color,
 * no legend. Bars grow from a square baseline to a 4px rounded end. With `selectable`, rows are buttons that emit `selected`.
 */
@Component({
  selector: 'save-app-bar-list',
  standalone: true,
  imports: [NgTemplateOutlet],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ul class="bar-list" [attr.aria-label]="ariaLabel() || null">
      @for (row of rows(); track row.key) {
        <li>
          @if (selectable()) {
            <button type="button" class="row selectable" [title]="row.tooltip" (click)="selected.emit(row.item)">
              <ng-container [ngTemplateOutlet]="content" [ngTemplateOutletContext]="{ $implicit: row }" />
            </button>
          } @else {
            <div class="row" [title]="row.tooltip">
              <ng-container [ngTemplateOutlet]="content" [ngTemplateOutletContext]="{ $implicit: row }" />
            </div>
          }
        </li>
      }
    </ul>
    <ng-template #content let-row>
      <span class="label">{{ row.item.label }}</span>
      <span class="bar-area">
        <span class="bar" [class.empty]="row.item.value <= 0" [style.--share]="row.share"></span>
        <span class="value">{{ row.item.display ?? row.item.value }}</span>
      </span>
    </ng-template>
  `,
  styles: [
    CHART_TOKENS,
    `
      .bar-list { margin: 0; padding: 0; list-style: none; display: grid; gap: var(--chart-row-gap, 0.35rem); }
      .row {
        display: grid; grid-template-columns: minmax(0, 38%) minmax(0, 1fr); align-items: center; gap: 0.6rem;
        width: 100%; min-height: var(--chart-row-height, 1.75rem); padding: 0.1rem 0.25rem; border: 0; border-radius: 0.4rem;
        background: transparent; color: var(--chart-text); font: inherit; font-size: 0.82rem; text-align: left;
      }
      .selectable { cursor: pointer; }
      .selectable:hover, .selectable:focus-visible { background: var(--chart-track); }
      .selectable:focus-visible { outline: 2px solid var(--chart-mark); outline-offset: 1px; }
      .label { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
      .bar-area { display: flex; align-items: center; gap: 0.4rem; min-width: 0; }
      /* 4rem stays free for the value at the tip ("12 cards"), so a full bar never pushes it out. */
      .bar { flex: 0 0 auto; width: calc((100% - 4rem) * var(--share, 0)); height: 0.7rem; min-width: 2px; border-radius: 0 4px 4px 0; background: var(--chart-mark); }
      .bar.empty { min-width: 0; }
      .value { flex: 0 0 auto; color: var(--chart-text-secondary); font-size: 0.78rem; }
    `,
  ],
})
export class BarListComponent {
  readonly items = input.required<readonly BarItem[]>();
  /** The value of a full-width bar; defaults to the largest value. */
  readonly max = input<number | null>(null);
  readonly selectable = input(false);
  readonly ariaLabel = input('');
  readonly selected = output<BarItem>();

  protected readonly rows = computed(() => {
    const items = this.items();
    const max = this.max() ?? Math.max(0, ...items.map((i) => i.value));
    return items.map((item) => {
      const share = max > 0 ? Math.max(0, Math.min(1, item.value / max)) : 0;
      return {
        item,
        key: item.id ?? item.label,
        share,
        tooltip: `${item.label}: ${item.display ?? item.value}${item.hint ? ` · ${item.hint}` : ''}`,
      };
    });
  });
}
