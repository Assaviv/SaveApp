import { ComponentFixture, TestBed } from '@angular/core/testing';
import { CardControlsComponent } from './card-controls.component';

describe('CardControlsComponent', () => {
  let fixture: ComponentFixture<CardControlsComponent>;
  let component: CardControlsComponent;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [CardControlsComponent],
    }).compileComponents();

    fixture = TestBed.createComponent(CardControlsComponent);
    component = fixture.componentInstance;
    component.isReadOnly = false;
    fixture.detectChanges();
  });

  it('shows save styling for editable cards and green styling for read-only cards', () => {
    const editButton = fixture.nativeElement.querySelector('.control .btn') as HTMLElement;

    expect(editButton.classList).toContain('save');
    expect(editButton.classList).not.toContain('green');

    component.isReadOnly = true;
    fixture.detectChanges();

    expect(editButton.classList).toContain('green');
    expect(editButton.classList).not.toContain('save');
  });

  it.each([
    ['edit', 0, 'edited'],
    ['tool box', 1, 'toolBoxToggled'],
    ['delete', 2, 'deleted'],
  ])('emits when the %s control is clicked', (_name, index, output) => {
    const emitted = jest.fn();
    component[output as 'edited' | 'toolBoxToggled' | 'deleted'].subscribe(emitted);
    // The sync-status dot precedes the buttons, so pick buttons by index, not :nth-child.
    fixture.nativeElement.querySelectorAll('.control .btn')[index].click();

    expect(emitted).toHaveBeenCalledTimes(1);
  });
});
