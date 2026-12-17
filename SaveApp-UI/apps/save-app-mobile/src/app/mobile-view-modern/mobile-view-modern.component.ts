import { CommonModule } from '@angular/common';
import { Component, ElementRef, inject, OnDestroy } from '@angular/core';
import { BehaviorSubject, combineLatest, distinctUntilChanged, map, Observable, of, shareReplay, switchMap } from 'rxjs';
import { CardResponse } from '@save-app/contracts';
import { CollectionsFacade } from '@save-app/data-access';
import { AnalyticsComponent } from '@save-app/feature-analytics';
import { CollectionSelection } from '@save-app/feature-collections';
import { CardHighlight } from '@save-app/feature-cards';
import { InputsManagmentService } from '@save-app/feature-inputs';
import { VectorSearchComponent } from '@save-app/feature-chat';
import { AuthService, LoginRequiredComponent } from '@save-app/feature-security';
import { NavItem, ThemeService } from '@save-app/ui';
import { SettingsComponent, SettingsPreferences } from '@save-app/feature-settings';
import { MobileCollectionsViewComponent } from './collections/mobile-collections-view/mobile-collections-view.component';
import { MobileBottomNavComponent } from './navigation/mobile-bottom-nav.component';
import { MobileCardsSectionComponent } from './cards/mobile-cards-section.component';
import { MobileHeaderComponent } from './header/mobile-header.component';
import { MobileSectionHeadingComponent } from './section-heading/mobile-section-heading.component';
import { MobileNavItem } from './mobile-view-modern.types';

type MobileSection = 'collections' | 'cards' | 'search' | 'analytics' | 'settings';

@Component({
  selector: 'save-app-mobile-view-modern',
  standalone: true,
  imports: [CommonModule, MobileCollectionsViewComponent, VectorSearchComponent, LoginRequiredComponent, SettingsComponent, AnalyticsComponent, MobileBottomNavComponent, MobileCardsSectionComponent, MobileHeaderComponent, MobileSectionHeadingComponent],
  templateUrl: './mobile-view-modern.component.html',
  styleUrl: './mobile-view-modern.component.scss',
})
export class MobileViewModernComponent {
  private readonly facade = inject(CollectionsFacade);
  readonly selection = inject(CollectionSelection);
  private readonly cardHighlight = inject(CardHighlight);
  readonly input = inject(InputsManagmentService);
  readonly theme = inject(ThemeService);
  readonly auth = inject(AuthService);
  readonly wavesEnabled = inject(SettingsPreferences).wavesEnabled;
  readonly hasUnsyncedChanges$ = this.facade.hasUnsyncedChanges$;
  readonly genericCollections = this.facade.collectionList$;
  readonly selectedId$ = this.selection.selectedId$;
  readonly selectedCollectionTitle$ = combineLatest([this.genericCollections, this.selectedId$]).pipe(
    map(([collections, selectedId]) => collections.find((collection) => collection.id === selectedId)?.title ?? 'Cards'),
  );
  readonly cards$ = this.selectedId$.pipe(switchMap((id) => id ? this.facade.cards$(id) : of([] as CardResponse[])));
  activeSection: MobileSection = 'collections';
  themesExpanded = false;
  readonly navItems: NavItem<MobileSection>[] = [
    { id: 'collections', label: 'Collections', icon: 'icons/data-collection.webp' },
    { id: 'cards', label: 'Cards', icon: 'icons/flash-card.webp' },
    { id: 'search', label: 'Search', icon: 'icons/ai-search.webp' },
    { id: 'analytics', label: 'Analytics', icon: 'icons/data-analytics.webp' },
    { id: 'settings', label: 'Settings', icon: 'icons/gear.webp' },
  ];
  readonly disabledSections$: Observable<MobileNavItem[]> =
    this.genericCollections.pipe(
      map(collections =>
        collections.length === 0
          ? [this.navItems[1] as MobileNavItem]
          : []
      ),
      distinctUntilChanged((a, b) =>
        JSON.stringify(a) === JSON.stringify(b)
      ),
      shareReplay(1)
    );
  setSection(section: MobileSection): void {
     this.activeSection = section;
  }

  /** A chat source opens its card: select its collection, flash the card and switch to Cards (no input focus on mobile). */
  openCard(card: CardResponse): void {
    this.selection.select(card.collectionId);
    this.cardHighlight.id.set(card.id);
    this.setSection('cards');
  }

  login(): void {
    void this.auth.login();
  }

  logout(): void {
    void this.auth.logout();
  }
}
