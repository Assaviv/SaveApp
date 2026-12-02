import { TestBed } from '@angular/core/testing';
import { BehaviorSubject } from 'rxjs';
import { DATA_ACCESS_CONFIG } from './config';
import { SYNC_ACTIVE } from './sync-active';

describe('SYNC_ACTIVE', () => {
  it('is true only while sync is enabled and the device is online', () => {
    const enabled = new BehaviorSubject(false);
    TestBed.configureTestingModule({
      providers: [{ provide: DATA_ACCESS_CONFIG, useValue: { apiBaseUrl: '/api', syncEnabled$: enabled } }],
    });
    const values: boolean[] = [];
    TestBed.inject(SYNC_ACTIVE).subscribe((v) => values.push(v));

    enabled.next(true);
    window.dispatchEvent(new Event('offline'));
    window.dispatchEvent(new Event('online'));
    enabled.next(true); // no change, no emission

    expect(values).toEqual([false, true, false, true]);
  });
});
