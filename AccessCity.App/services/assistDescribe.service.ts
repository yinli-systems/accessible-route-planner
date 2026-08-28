import { Platform } from 'react-native';

export type AssistDescribeMode = 'scene' | 'ocr' | 'obstacle';

export type AssistDescribeResult = {
  mode: AssistDescribeMode;
  utterance: string;
  clock: string | null;
  ocr: string[];
  hazard: string | null;
  confidence: number;
  abstain: boolean;
  forRouteDecision: false;
};

export class AssistDescribeUnavailableError extends Error {
  constructor(message = 'Describe is local — start the VLM server') {
    super(message);
    this.name = 'AssistDescribeUnavailableError';
  }
}

export function resolveLocalVlmUrl(): string {
  const env = process.env.EXPO_PUBLIC_LOCAL_VLM_URL?.trim();
  if (env) return env.replace(/\/$/, '');
  if (Platform.OS === 'android') return 'http://10.0.2.2:8096';
  return 'http://127.0.0.1:8096';
}

function asMode(value: unknown): AssistDescribeMode {
  if (value === 'ocr' || value === 'obstacle' || value === 'scene') return value;
  return 'scene';
}

export function normalizeDescribeResult(payload: unknown, fallbackMode: AssistDescribeMode): AssistDescribeResult {
  const record = payload && typeof payload === 'object' ? (payload as Record<string, unknown>) : {};
  const utterance = typeof record.utterance === 'string' ? record.utterance.trim() : '';
  const clock = typeof record.clock === 'string' && record.clock.trim() ? record.clock.trim() : null;
  const ocr = Array.isArray(record.ocr)
    ? record.ocr.map((item) => String(item).trim()).filter(Boolean)
    : [];
  const hazard = typeof record.hazard === 'string' && record.hazard.trim() ? record.hazard.trim() : null;
  const confidence = Number(record.confidence);
  return {
    mode: asMode(record.mode) || fallbackMode,
    utterance,
    clock,
    ocr,
    hazard,
    confidence: Number.isFinite(confidence) ? Math.min(1, Math.max(0, confidence)) : 0,
    abstain: Boolean(record.abstain) || !utterance,
    forRouteDecision: false,
  };
}

export async function describeWithLocalVlm(options: {
  imageBase64: string;
  mode: AssistDescribeMode;
  heading?: number | null;
  currentStep?: string | null;
  signal?: AbortSignal;
}): Promise<AssistDescribeResult> {
  const url = `${resolveLocalVlmUrl()}/v1/assist/describe`;
  let response: Response;
  try {
    response = await fetch(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      signal: options.signal,
      body: JSON.stringify({
        images: [{ imageBase64: options.imageBase64 }],
        mode: options.mode,
        heading: options.heading ?? undefined,
        currentStep: options.currentStep ?? undefined,
      }),
    });
  } catch {
    throw new AssistDescribeUnavailableError();
  }

  if (!response.ok) {
    throw new AssistDescribeUnavailableError();
  }

  const payload = await response.json();
  const result = normalizeDescribeResult(payload, options.mode);
  if (!result.utterance) {
    throw new AssistDescribeUnavailableError();
  }
  return result;
}
