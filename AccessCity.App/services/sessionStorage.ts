import { Platform } from 'react-native';
import * as SecureStore from 'expo-secure-store';

export const TOKEN_KEY = 'ac_access_token';
export const REFRESH_TOKEN_KEY = 'ac_refresh_token';
export const USER_KEY = 'ac_user_data';

const isWeb = Platform.OS === 'web';
const webCredentialKeys = new Set([TOKEN_KEY, REFRESH_TOKEN_KEY]);

/**
 * expo-secure-store on web ships an empty native stub, so setItemAsync calls
 * setValueWithKeyAsync on undefined. Web access/refresh credentials are
 * HttpOnly cookies; localStorage is retained only for profile metadata and
 * clearing legacy token keys during migration.
 */
export async function setItemAsync(
  key: string,
  value: string,
  options?: SecureStore.SecureStoreOptions
): Promise<void> {
  if (isWeb) {
    if (typeof localStorage === 'undefined') {
      throw new Error('localStorage is not available');
    }

    // Fail closed during migration: even a future caller cannot accidentally
    // reintroduce bearer credentials into browser storage. Web sessions are
    // exclusively carried by HttpOnly cookies.
    if (webCredentialKeys.has(key)) {
      localStorage.removeItem(key);
      return;
    }

    localStorage.setItem(key, value);
    return;
  }
  await SecureStore.setItemAsync(key, value, options);
}

export async function getItemAsync(
  key: string,
  options?: SecureStore.SecureStoreOptions
): Promise<string | null> {
  if (isWeb) {
    if (typeof localStorage === 'undefined') {
      return null;
    }
    if (webCredentialKeys.has(key)) {
      return null;
    }
    return localStorage.getItem(key);
  }
  return SecureStore.getItemAsync(key, options);
}

export async function deleteItemAsync(
  key: string,
  options?: SecureStore.SecureStoreOptions
): Promise<void> {
  if (isWeb) {
    if (typeof localStorage !== 'undefined') {
      localStorage.removeItem(key);
    }
    return;
  }
  await SecureStore.deleteItemAsync(key, options);
}
