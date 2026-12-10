import { TestBed } from '@angular/core/testing';
import { CardResponse } from '@save-app/contracts';
import { CollectionsFacade } from '@save-app/data-access';
import { CardActions } from '../../card-actions';
import { ImageCardComponent } from './image-card.component';

function create(value?: unknown): ImageCardComponent {
  TestBed.resetTestingModule().configureTestingModule({
    providers: [
      { provide: CardActions, useValue: {} },
      { provide: CollectionsFacade, useValue: null },
    ],
  });
  const component = TestBed.runInInjectionContext(
    () => new ImageCardComponent(),
  );
  component.card = { key: 'Cat', value } as CardResponse;
  return component;
}

describe('ImageCardComponent', () => {
  it('quotes the photo URL as a CSS string', () => {
    expect(create('https://x.test/a(1).png').photoImage).toBe(
      'url("https://x.test/a(1).png")',
    );
  });

  it('has no background without a photo', () => {
    expect(create('').photoImage).toBeNull();
    expect(create(undefined).photoImage).toBeNull();
  });
});
