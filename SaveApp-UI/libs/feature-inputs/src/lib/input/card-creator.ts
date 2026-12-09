import { CardRequest } from "@save-app/contracts";

export abstract class CardCreator {
  abstract create(draft: CardRequest): void;
}
