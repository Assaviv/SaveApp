import { TestBed } from '@angular/core/testing';
import { AuthService } from '@save-app/feature-security';
import { provideSettings, SettingsSection } from '../settings.config';
import { SettingsComponent } from './settings.component';

function render(sections: SettingsSection[]): HTMLElement {
  TestBed.configureTestingModule({
    imports: [SettingsComponent],
    providers: [
      provideSettings({ sections }),
      { provide: AuthService, useValue: { hasAccess: false, username: undefined } },
    ],
  });
  const fixture = TestBed.createComponent(SettingsComponent);
  fixture.detectChanges();
  return fixture.nativeElement;
}

describe('SettingsComponent', () => {
  it('shows only the configured sections', () => {
    const el = render(['account', 'appearance']);

    expect(el.querySelector('.settings-account')).not.toBeNull();
    expect(el.querySelector('.theme-heading')).not.toBeNull();
    expect(el.querySelector('.toggle-setting')).toBeNull();
  });

  it('shows the waves toggle when configured', () => {
    const el = render(['waves']);

    expect(el.querySelector('.toggle-setting')).not.toBeNull();
    expect(el.querySelector('.settings-account')).toBeNull();
  });
});
