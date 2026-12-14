import { TestBed } from '@angular/core/testing';
import { ThemeService } from './theme.service';

describe('ThemeService', () => {
  let service: ThemeService;

  beforeEach(() => {
    TestBed.configureTestingModule({});
    service = TestBed.inject(ThemeService);
  });

  it('starts with the system theme when nothing is stored', () => {
    expect(service.bgcolor()).toBe('system');
  });

  it('updates the background through the setter', () => {
    service.setBgcolor = 'elemental-dark';

    expect(service.bgcolor()).toBe('elemental-dark');
  });
});
