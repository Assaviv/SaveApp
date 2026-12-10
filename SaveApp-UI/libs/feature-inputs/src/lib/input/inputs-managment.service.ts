import { Injectable } from '@angular/core';
import { BehaviorSubject } from 'rxjs';
import { CardType } from '@save-app/contracts';

// The ➕ cycles through the types in the contract's order.
// AUDIO has no chip: the Media chip picks it.
const CARD_TYPES = Object.values(CardType).filter((t) => t !== CardType.AUDIO);

@Injectable({
  providedIn: 'root',
})
export class InputsManagmentService {
  private cardTypeIndex = 0;

  private inputCardBehaviorSubject!: BehaviorSubject<CardType>;

  constructor() {
    this.inputCardBehaviorSubject = new BehaviorSubject<CardType>(
      CardType.SUBJECT,
    );
  }

  public changeInput(cardType: CardType) {
    if (cardType == null) return;

    this.cardTypeIndex = CARD_TYPES.indexOf(cardType === CardType.AUDIO ? CardType.IMAGE : cardType);
    this.inputCardBehaviorSubject.next(cardType);
  }

  public changeToNextInput() {
    this.changeInput(this.nextCardType);
  }

  public changeToPreviousInput() {
    this.changeInput(this.prevCardType);
  }

  public get inputType$(): BehaviorSubject<CardType> {
    return this.inputCardBehaviorSubject;
  }

  public get currentInput(): CardType {
    return this.inputCardBehaviorSubject.getValue();
  }

  private get nextCardType(): CardType {
    this.cardTypeIndex = (this.cardTypeIndex + 1) % CARD_TYPES.length;

    return CARD_TYPES[this.cardTypeIndex];
  }

  private get prevCardType(): CardType {
    this.cardTypeIndex = (this.cardTypeIndex - 1 + CARD_TYPES.length) % CARD_TYPES.length;

    return CARD_TYPES[this.cardTypeIndex];
  }
}
