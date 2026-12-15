import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { BarItem, BarListComponent } from './bar-list.component';
import { ColumnChartComponent, ColumnItem } from './column-chart.component';
import { ProgressBarComponent } from './progress-bar.component';

@Component({
  standalone: true,
  imports: [BarListComponent, ColumnChartComponent, ProgressBarComponent],
  template: `
    <save-app-bar-list [items]="bars()" [selectable]="selectable()" (selected)="picked = $event" />
    <save-app-column-chart [items]="columns()" ariaLabel="Cards per week" />
    <save-app-progress-bar [value]="done()" [max]="total()" label="Done" />
  `,
})
class HostComponent {
  bars = signal<BarItem[]>([]);
  selectable = signal(false);
  columns = signal<ColumnItem[]>([]);
  done = signal(0);
  total = signal(0);
  picked: BarItem | null = null;
}

describe('chart parts', () => {
  let fixture: ComponentFixture<HostComponent>;
  let host: HostComponent;
  const el = () => fixture.nativeElement as HTMLElement;
  const all = (selector: string) => Array.from(el().querySelectorAll<HTMLElement>(selector));

  beforeEach(() => {
    fixture = TestBed.createComponent(HostComponent);
    host = fixture.componentInstance;
  });

  describe('BarListComponent', () => {
    it('scales bars to the largest value and prints each value (or its display) at the tip', () => {
      host.bars.set([{ label: 'Story', value: 10 }, { label: 'Link', value: 5, display: '5 cards' }, { label: 'None', value: 0 }]);
      fixture.detectChanges();

      expect(all('.label').map((e) => e.textContent)).toEqual(['Story', 'Link', 'None']);
      expect(all('.value').map((e) => e.textContent)).toEqual(['10', '5 cards', '0']);
      expect(all('.bar').map((e) => e.style.getPropertyValue('--share'))).toEqual(['1', '0.5', '0']);
      expect(all('.bar')[2].classList).toContain('empty');
      expect(all('button')).toHaveLength(0);
    });

    it('emits the item a selectable row is clicked for', () => {
      const games = { id: 'g', label: 'Games', value: 3 };
      host.bars.set([games]);
      host.selectable.set(true);
      fixture.detectChanges();

      all('button.row')[0].click();

      expect(host.picked).toBe(games);
    });
  });

  describe('ColumnChartComponent', () => {
    it('draws columns to scale and labels only the peak and the last value', () => {
      host.columns.set([{ label: 'w1', value: 2 }, { label: 'w2', value: 8 }, { label: 'w3', value: 0 }, { label: 'w4', value: 4 }]);
      fixture.detectChanges();

      expect(all('.column').map((e) => e.style.height)).toEqual(['25%', '100%', '0%', '50%']);
      expect(all('.cap').map((e) => e.textContent)).toEqual(['8', '4']);
      expect(all('tbody tr').map((r) => r.textContent)).toEqual(['w12', 'w28', 'w30', 'w44']); // the screen-reader table
      expect(el().querySelector('caption')?.textContent).toBe('Cards per week');
    });

    it('shows every n-th x label plus the last one', () => {
      host.columns.set(Array.from({ length: 12 }, (_, i) => ({ label: `L${i}`, value: i })));
      fixture.detectChanges();

      expect(all('.tick').map((e) => e.textContent).filter(Boolean)).toEqual(['L0', 'L4', 'L8', 'L11']);
    });

    it('draws nothing tall for all-zero data', () => {
      host.columns.set([{ label: 'a', value: 0 }, { label: 'b', value: 0 }]);
      fixture.detectChanges();

      expect(all('.column').map((e) => e.style.height)).toEqual(['0%', '0%']);
      expect(all('.cap')).toHaveLength(0);
    });
  });

  describe('ProgressBarComponent', () => {
    it('fills the done share and exposes it as a progressbar', () => {
      host.done.set(2);
      host.total.set(5);
      fixture.detectChanges();

      const bar = el().querySelector('[role="progressbar"]');
      expect(bar?.getAttribute('aria-valuenow')).toBe('2');
      expect(bar?.getAttribute('aria-valuemax')).toBe('5');
      expect(all('.fill')[0].style.width).toBe('40%');
    });

    it('is empty when there is nothing to do', () => {
      fixture.detectChanges();

      expect(all('.fill')[0].style.width).toBe('0%');
    });
  });
});
