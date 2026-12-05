# feature-settings

The settings panel shared by the web and mobile apps (`<save-app-settings>`).

Each app chooses which sections it shows, and in what order:

```ts
// app.config.ts
provideSettings({ sections: ['account', 'appearance'] }),            // web
provideSettings({ sections: ['account', 'waves', 'appearance'] }),   // mobile
```

| Section | What it does |
|---|---|
| `account` | Shows the user and signs in or out (`AuthService`). |
| `waves` | Toggles the wave background (`SettingsPreferences.wavesEnabled`). Mobile only. |
| `appearance` | Theme picker (`ThemeService`). |

`SettingsPreferences` holds the non-theme preferences as signals saved in localStorage; read them from any view (the mobile shell reads `wavesEnabled`).

To add a setting: add it to `SettingsSection`, add a `@case` in `settings.component.html`, and add it to the `provideSettings` call of each app that supports it.

Run `nx test feature-settings` to execute the unit tests.
