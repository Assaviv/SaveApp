import { NgClass } from '@angular/common';
import { Component, inject } from '@angular/core';
import { bgcolor } from '@save-app/models';
import { AuthService } from '@save-app/feature-security';
import { ThemeService } from '@save-app/ui';
import { SETTINGS_CONFIG, SettingsSection, THEME_OPTIONS } from '../settings.config';
import { SettingsPreferences } from '../settings-preferences.service';

@Component({
  selector: 'save-app-settings',
  standalone: true,
  imports: [NgClass],
  templateUrl: './settings.component.html',
  styleUrl: './settings.component.scss',
})
export class SettingsComponent {
  readonly auth = inject(AuthService);
  readonly theme = inject(ThemeService);
  readonly preferences = inject(SettingsPreferences);
  readonly sections = inject(SETTINGS_CONFIG).sections;
  readonly themes = THEME_OPTIONS;
  themesExpanded = false;

  shows(section: SettingsSection): boolean {
    return this.sections.includes(section);
  }

  setTheme(theme: bgcolor): void {
    this.theme.setBgcolor = theme;
  }

  toggleSignIn(): void {
    void (this.auth.hasAccess ? this.auth.logout() : this.auth.login());
  }
}
