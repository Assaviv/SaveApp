import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { of } from 'rxjs';
import { CollectionsFacade, DATA_ACCESS_CONFIG, SYNC_ACTIVE } from '@save-app/data-access';
import { CollectionSelection } from '@save-app/feature-collections';
import { CardType } from '@save-app/contracts';
import { CardSuggestService } from './card-suggest.service';

describe('CardSuggestService', () => {
  const setup = (active: boolean) => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: DATA_ACCESS_CONFIG, useValue: { apiBaseUrl: '/api' } },
        { provide: SYNC_ACTIVE, useValue: of(active) },
        { provide: CollectionsFacade, useValue: { cards$: () => of([{ key: 'Cat', value: 'Likes fish' }]) } },
        { provide: CollectionSelection, useValue: { selectedCollection$: of({ id: 'c1', title: 'Pets', description: 'My pets' }) } },
      ],
    });
    return { service: TestBed.inject(CardSuggestService), http: TestBed.inject(HttpTestingController) };
  };

  it('sends nothing while signed out or offline', () => {
    const { service, http } = setup(false);
    const next = jest.fn();

    service.suggest(CardType.KEY_VALUE, 'Dog', 'My favorite p').subscribe(next);

    http.expectNone('/api/Suggest');
    expect(next).not.toHaveBeenCalled();
  });

  it('posts the field and the collection context while active', () => {
    const { service, http } = setup(true);
    const next = jest.fn();

    service.suggest(CardType.KEY_VALUE, 'Dog', 'My favorite p').subscribe(next);

    const req = http.expectOne('/api/Suggest');
    expect(req.request.body).toEqual({
      cardType: CardType.KEY_VALUE,
      key: 'Dog',
      value: 'My favorite p',
      collection: { title: 'Pets', description: 'My pets', examples: [{ key: 'Cat', value: 'Likes fish' }] },
    });
    req.flush({ text: 'et is a dog' });
    expect(next).toHaveBeenCalledWith('et is a dog');
  });
});
