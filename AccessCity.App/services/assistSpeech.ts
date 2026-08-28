import { Platform } from 'react-native';
import * as Speech from 'expo-speech';

const RATE = 0.92;
const LANGUAGE = 'en-GB';

export type SpeakOptions = {
  onChunk?: (chunk: string) => void;
};

const ttsQueue: string[] = [];

export function splitUtterance(text: string): string[] {
  const trimmed = text.trim();
  if (!trimmed) return [];
  const parts = trimmed.split(/(?<=[.!?])\s+/).map((part) => part.trim()).filter(Boolean);
  return parts.length ? parts : [trimmed];
}

export function queuedPhrases(): string[] {
  return [...ttsQueue];
}

export function clearSpeechQueue(): void {
  ttsQueue.length = 0;
}

function speakWeb(text: string, onChunk?: (chunk: string) => void): Promise<void> {
  const synth = typeof globalThis !== 'undefined'
    ? (globalThis as typeof globalThis & { speechSynthesis?: SpeechSynthesis }).speechSynthesis
    : undefined;
  if (!synth || typeof SpeechSynthesisUtterance === 'undefined') {
    onChunk?.(text);
    return Promise.resolve();
  }

  return new Promise((resolve) => {
    const utterance = new SpeechSynthesisUtterance(text);
    utterance.lang = LANGUAGE;
    utterance.rate = RATE;
    utterance.onstart = () => onChunk?.(text);
    utterance.onend = () => resolve();
    utterance.onerror = () => resolve();
    synth.cancel();
    synth.speak(utterance);
  });
}

function speakNative(text: string, onChunk?: (chunk: string) => void): Promise<void> {
  return new Promise((resolve) => {
    onChunk?.(text);
    Speech.speak(text, {
      language: LANGUAGE,
      rate: RATE,
      onDone: () => resolve(),
      onStopped: () => resolve(),
      onError: () => resolve(),
    });
  });
}

export async function speakEnGb(text: string, options: SpeakOptions = {}): Promise<void> {
  const chunks = splitUtterance(text);
  ttsQueue.push(...chunks);
  Speech.stop();
  if (Platform.OS === 'web') {
    const synth = typeof globalThis !== 'undefined'
      ? (globalThis as typeof globalThis & { speechSynthesis?: SpeechSynthesis }).speechSynthesis
      : undefined;
    synth?.cancel();
  }

  for (const chunk of chunks) {
    if (Platform.OS === 'web') {
      await speakWeb(chunk, options.onChunk);
    } else {
      await speakNative(chunk, options.onChunk);
    }
  }
}

export function stopSpeaking(): void {
  Speech.stop();
  if (Platform.OS === 'web') {
    const synth = typeof globalThis !== 'undefined'
      ? (globalThis as typeof globalThis & { speechSynthesis?: SpeechSynthesis }).speechSynthesis
      : undefined;
    synth?.cancel();
  }
}

export const SPEAK_FOR_ME_PHRASES = [
  {
    id: 'hello',
    label: 'Hello',
    text: 'Hello. I am using this phone to speak for me.',
  },
  {
    id: 'lift',
    label: 'Where is the lift?',
    text: 'Excuse me, where is the lift?',
  },
  {
    id: 'tactile',
    label: 'Tactile paving',
    text: 'Can you point to the tactile paving, please?',
  },
  {
    id: 'help',
    label: 'I need help',
    text: 'I need a little help finding my way. Thank you.',
  },
  {
    id: 'thanks',
    label: 'Thank you',
    text: 'Thank you.',
  },
] as const;
