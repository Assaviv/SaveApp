import { AudioCardValue } from '@save-app/contracts';

/** What an audio file's tags give a new card: its value, plus a title for the card's key. */
export interface AudioTags {
  value: AudioCardValue;
  title?: string;
}

const COVER_SIZE = 512;

/** Reads the file as a data URL and its tags (title, artist, album, cover). Missing or unreadable tags are left out. */
export async function readAudioFile(file: File): Promise<AudioTags> {
  const [src, tags] = await Promise.all([toDataUrl(file), readTags(file)]);
  return { value: { src, ...tags.value }, title: tags.title };
}

async function readTags(file: File): Promise<{ value: Omit<AudioCardValue, 'src'>; title?: string }> {
  try {
    // Loaded on demand: keeps the tag parser out of the initial bundle.
    const { parseBlob } = await import('music-metadata');
    const { common } = await parseBlob(file, { skipPostHeaders: true });
    const picture = common.picture?.[0];
    const cover = picture ? await shrinkCover(new Blob([picture.data], { type: picture.format })) : undefined;
    return {
      title: common.title?.trim() || undefined,
      value: omitEmpty({ artist: common.artist?.trim(), album: common.album?.trim(), cover }),
    };
  } catch {
    return { value: {} }; // a file with no or broken tags still makes a card
  }
}

/** Embedded covers can be several MB; a 512px JPEG keeps the synced card small. */
async function shrinkCover(blob: Blob): Promise<string | undefined> {
  try {
    const bitmap = await createImageBitmap(blob);
    const scale = Math.min(1, COVER_SIZE / Math.max(bitmap.width, bitmap.height));
    const canvas = document.createElement('canvas');
    canvas.width = Math.round(bitmap.width * scale);
    canvas.height = Math.round(bitmap.height * scale);
    canvas.getContext('2d')?.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    bitmap.close();
    return canvas.toDataURL('image/jpeg', 0.8);
  } catch {
    return undefined;
  }
}

function toDataUrl(file: Blob): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result as string);
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(file);
  });
}

function omitEmpty<T extends object>(o: T): Partial<T> {
  return Object.fromEntries(Object.entries(o).filter(([, v]) => v)) as Partial<T>;
}
