import type { AssistNavTurn } from './assistSession';
import type { VoiceStep } from '@/components/MapView/voiceGuidance';

export function classifyTurn(instruction: string): AssistNavTurn {
  const text = instruction.toLowerCase();
  if (text.includes('arrive') || text.includes('destination')) return 'arrive';
  if (text.includes('hazard') || text.includes('caution') || text.includes('uneven')) return 'hazard';
  if (/\bleft\b/.test(text)) return 'left';
  if (/\bright\b/.test(text)) return 'right';
  return 'straight';
}

export function streetNameFromInstruction(instruction: string): string {
  const onto = instruction.match(/onto\s+([^.,]+)/i);
  if (onto?.[1]) return onto[1].trim();
  const along = instruction.match(/along\s+([^.,]+)/i);
  if (along?.[1]) return along[1].trim();
  return '';
}

export function distanceLabelFromMetres(metres: number | null | undefined): string {
  if (metres == null || !Number.isFinite(metres)) return '';
  if (metres >= 1000) return `${(metres / 1000).toFixed(1)} km`;
  return `${Math.max(1, Math.round(metres))} m`;
}

export function landmarkStyleInstruction(instruction: string, landmark?: string | null): string {
  const base = instruction.trim().replace(/[.]+$/g, '');
  if (landmark && landmark.trim()) {
    return `${base}. ${landmark.trim()} on your left.`;
  }
  return `${base}.`;
}

export function nearestLandmarkTitle(
  lat: number,
  lng: number,
  points: Array<{ title?: string; latitude: number; longitude: number }>,
  maxMetres = 80,
): string | null {
  let best: string | null = null;
  let bestDistance = maxMetres;

  for (const point of points) {
    if (!point.title) continue;
    const distance = haversineMetres(lat, lng, point.latitude, point.longitude);
    if (distance <= bestDistance) {
      bestDistance = distance;
      best = point.title;
    }
  }

  return best;
}

export function haversineMetres(lat1: number, lng1: number, lat2: number, lng2: number): number {
  const radius = 6371e3;
  const phi1 = (lat1 * Math.PI) / 180;
  const phi2 = (lat2 * Math.PI) / 180;
  const deltaPhi = ((lat2 - lat1) * Math.PI) / 180;
  const deltaLambda = ((lng2 - lng1) * Math.PI) / 180;
  const a =
    Math.sin(deltaPhi / 2) * Math.sin(deltaPhi / 2)
    + Math.cos(phi1) * Math.cos(phi2) * Math.sin(deltaLambda / 2) * Math.sin(deltaLambda / 2);
  return radius * 2 * Math.atan2(Math.sqrt(a), Math.sqrt(1 - a));
}

export function fallbackGuidanceUtterance(instruction: string | null | undefined): string {
  const text = instruction?.trim();
  if (text) return text;
  return 'Describe is local — start the VLM server. I can still speak your route steps when navigation is on.';
}

export function arrowForTurn(turn: AssistNavTurn): string {
  if (turn === 'left') return '←';
  if (turn === 'right') return '→';
  if (turn === 'arrive') return '●';
  if (turn === 'hazard') return '!';
  return '↑';
}

export function instructionsFromRouteSteps(raw: unknown): string[] {
  const list = Array.isArray(raw) ? raw : [];
  const out: string[] = [];
  for (const item of list) {
    if (!item || typeof item !== 'object') continue;
    const record = item as Record<string, unknown>;
    for (const key of ['instruction', 'text', 'description', 'name']) {
      const value = record[key];
      if (typeof value === 'string' && value.trim()) {
        out.push(value.trim());
        break;
      }
    }
  }
  return out;
}

export function currentVoiceStep(steps: VoiceStep[], index: number): VoiceStep | null {
  if (!steps.length) return null;
  const safe = Math.max(0, Math.min(index, steps.length - 1));
  return steps[safe] ?? null;
}
