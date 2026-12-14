import { Component, inject, Input } from '@angular/core';
import { BehaviorSubject, combineLatest, map, Observable } from 'rxjs';
import { CollectionMetadataResponse } from '@save-app/contracts';
import { CollectionsFacade } from '@save-app/data-access';
import { CollectionModernComponent } from '../collection/collection-modern.component';
import { CollectionSelection } from '../collection-selection.service';
import { CommonModule } from '@angular/common';
import { CollectionToolbarComponent } from './collection-toolbar/collection-toolbar.component';
import { CollectionCreateFormComponent } from './collection-create-form/collection-create-form.component';
import { AuthService } from '@save-app/feature-security';

@Component({
  selector: 'save-app-collections-view-modern',
  standalone: true,
  imports: [CommonModule, CollectionModernComponent, CollectionToolbarComponent, CollectionCreateFormComponent],
  templateUrl: './collections-view-modern.component.html',
  styleUrl: './collections-view-modern.component.scss',
})
export class CollectionViewModernComponent {
private readonly facade = inject(CollectionsFacade);
  private readonly selection = inject(CollectionSelection);
  readonly auth = inject(AuthService);
  private readonly searchQuery$ = new BehaviorSubject<string>('');

  searchQuery = '';
  editMode = false;
  showCreateForm = false;
  filteredCollections$!: Observable<CollectionMetadataResponse[]>;

    @Input() set collections(value: Observable<CollectionMetadataResponse[]>) {
      this.filteredCollections$ = combineLatest([value, this.searchQuery$]).pipe(
        map(([collections, query]) => {
          const normalizedQuery = query.trim().toLocaleLowerCase();
          return collections.filter((collection) =>
            `${collection.title} ${collection.description ?? ''}`
              .toLocaleLowerCase()
              .includes(normalizedQuery),
          );
        }),
      );
    }

    onSearchChange(query: string): void {
      this.searchQuery = query;
      this.searchQuery$.next(query);
    }

    syncCollections(): void {
      this.facade.syncNow();
    }

    toggleCreateForm(): void {
      this.showCreateForm = !this.showCreateForm;
    }
  
    protected get selectedCollection(): string {
      return this.selection.selectedId() ?? '';
    }

    trackById(_: number, collection: CollectionMetadataResponse): string {
      return collection.id;
    }
}
