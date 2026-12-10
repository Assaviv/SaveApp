import { Component } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { CardBuilderComponent } from '../../card/card-builder-component/card-builder-component';

let nextId = 0;

@Component({
  selector: 'save-app-image-card',
  standalone: true,
  imports: [FormsModule, CardBuilderComponent],
  templateUrl: './image-card.component.html',
  styleUrls: ['./image-card.component.scss'],
})
export class ImageCardComponent extends CardBuilderComponent {
  readonly fileInputId = `image-file-${nextId++}`;

  // A style binding (no sanitizer bypass); JSON quotes the URL as a CSS string, so a link with ')' can't break it.
  get photoImage(): string | null {
    return typeof this.card.value === 'string' && this.card.value
      ? `url(${JSON.stringify(this.card.value)})`
      : null;
  }

  handleImageInput(event: Event) {
    const file = (event.target as HTMLInputElement).files?.[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => (this.card.value = reader.result as string);
    reader.readAsDataURL(file);
  }
}
