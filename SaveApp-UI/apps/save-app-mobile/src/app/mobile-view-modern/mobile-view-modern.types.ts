export type MobileSection = 'collections' | 'cards' | 'search' | 'analytics' | 'settings';

export interface MobileNavItem {
  id: MobileSection;
  label: string;
  icon: string;
}

export const MOBILE_NAV_ITEMS: MobileNavItem[] = [
  { id: 'collections', label: 'Collections', icon: 'icons/data-collection.webp' },
  { id: 'cards', label: 'Cards', icon: 'icons/flash-card.webp' },
  { id: 'search', label: 'Search', icon: 'icons/ai-search.webp' },
  { id: 'analytics', label: 'Analytics', icon: 'icons/data-analytics.webp' },
  { id: 'settings', label: 'Settings', icon: 'icons/gear.webp' },
];
