import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { CHART_TOKENS } from './chart-tokens';

/** A thin meter: the filled share of `value / max` over a lighter track of the same color. */
@Component({
  selector: 'save-app-progress-bar',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="track" role="progressbar" aria-valuemin="0" [attr.aria-valuemax]="max()" [attr.aria-valuenow]="value()"
         [attr.aria-label]="label() || null" [title]="value() + ' / ' + max()">
      <div class="fill" [style.width.%]="percent()"></div>
    </div>
  `,
  styles: [
    CHART_TOKENS,
    `
      .track { height: 0.5rem; border-radius: 999px; background: var(--chart-track); overflow: hidden; }
      .fill { height: 100%; border-radius: 999px; background: var(--chart-mark); }
    `,
  ],
})
export class ProgressBarComponent {
  readonly value = input.required<number>();
  readonly max = input.required<number>();
  readonly label = input('');

  protected readonly percent = computed(() => {
    const max = this.max();
    return max > 0 ? Math.max(0, Math.min(100, (this.value() / max) * 100)) : 0;
  });
}
