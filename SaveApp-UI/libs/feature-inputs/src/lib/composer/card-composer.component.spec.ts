import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { CardType } from '@save-app/models';
import { CardCreator } from '../input/card-creator';
import { InputsManagmentService } from '../input/inputs-managment.service';
import { CardComposerComponent } from './card-composer.component';

describe('CardComposerComponent', () => {
  let fixture: ComponentFixture<CardComposerComponent>;
  let component: CardComposerComponent;
  let create: jest.Mock;

  beforeEach(async () => {
    create = jest.fn();
    await TestBed.configureTestingModule({
      imports: [CardComposerComponent],
      providers: [
        { provide: CardCreator, useValue: { create } },
        provideNoopAnimations(),
      ],
    }).compileComponents();
    TestBed.inject(InputsManagmentService).changeInput(CardType.SUBJECT);

    fixture = TestBed.createComponent(CardComposerComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  const chip = (label: string) => {
    const found = fixture.debugElement.queryAll(By.css('.type-chip')).find((c) => c.nativeElement.textContent.includes(label));
    if (!found) throw new Error(`No chip ${label}`);
    return found;
  };

  it('switches type from a chip and shows its fields', () => {
    chip('Story').nativeElement.click();
    fixture.detectChanges();

    expect(component.type()).toBe(CardType.STORY);
    expect(chip('Story').nativeElement.getAttribute('aria-checked')).toBe('true');
    expect(fixture.debugElement.queryAll(By.css('textarea'))).toHaveLength(2);
  });

  it('keeps the title when the type changes', () => {
    component.inputForm.patchValue({ keyInput: 'Dog' });
    component.selectType(CardType.KEY_VALUE);

    expect(component.inputForm.value.keyInput).toBe('Dog');
    expect(component.inputForm.invalid).toBe(true); // the value is now required
  });

  it('creates a note from the title alone', () => {
    component.inputForm.patchValue({ keyInput: 'Buy milk' });
    component.submit();

    expect(create).toHaveBeenCalledWith({ cardType: CardType.SUBJECT, key: 'Buy milk', value: undefined });
  });

  it('sends a to-do as a boolean, even after a reset', () => {
    component.selectType(CardType.CHECKBOX);
    component.inputForm.patchValue({ keyInput: 'Call mom' });
    component.submit();
    component.inputForm.patchValue({ keyInput: 'Pay rent' });
    component.submit();

    expect(create).toHaveBeenNthCalledWith(1, { cardType: CardType.CHECKBOX, key: 'Call mom', value: false });
    expect(create).toHaveBeenNthCalledWith(2, { cardType: CardType.CHECKBOX, key: 'Pay rent', value: false });
  });

  it('validates and normalizes links', () => {
    component.selectType(CardType.LINK);
    component.inputForm.patchValue({ keyInput: 'Docs', valueInput: 'not a link' });
    expect(component.inputForm.invalid).toBe(true);

    component.inputForm.patchValue({ valueInput: 'angular.dev' });
    component.submit();

    expect(create).toHaveBeenCalledWith({ cardType: CardType.LINK, key: 'Docs', value: 'https://angular.dev' });
  });

  it('pastes the clipboard at the caret of the field edited last', async () => {
    Object.defineProperty(navigator, 'clipboard', { value: { readText: () => Promise.resolve('milk') }, configurable: true });
    component.selectType(CardType.STORY);
    fixture.detectChanges();
    const [title, value] = fixture.debugElement.queryAll(By.css('textarea')).map((d) => d.nativeElement as HTMLTextAreaElement);
    title.value = 'Buy ';
    title.dispatchEvent(new Event('input'));
    value.focus();
    title.focus();
    title.setSelectionRange(4, 4);

    await component.paste();

    expect(component.inputForm.value.keyInput).toBe('Buy milk');
    expect(component.inputForm.value.valueInput).toBe('');
  });

  it('does not create a card from an invalid form', () => {
    component.submit();
    expect(create).not.toHaveBeenCalled();
  });
});
