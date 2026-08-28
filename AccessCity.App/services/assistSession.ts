export type AssistNavTurn = 'left' | 'right' | 'straight' | 'arrive' | 'hazard';

export type AssistNavState = {
  active: boolean;
  destination: string;
  instruction: string;
  streetName: string;
  distanceLabel: string;
  turn: AssistNavTurn;
  stepIndex: number;
  stepCount: number;
};

const IDLE: AssistNavState = {
  active: false,
  destination: '',
  instruction: '',
  streetName: '',
  distanceLabel: '',
  turn: 'straight',
  stepIndex: 0,
  stepCount: 0,
};

type Listener = (state: AssistNavState) => void;

let current: AssistNavState = IDLE;
const listeners = new Set<Listener>();

export function getAssistNavState(): AssistNavState {
  return current;
}

export function subscribeAssistNav(listener: Listener): () => void {
  listeners.add(listener);
  listener(current);
  return () => {
    listeners.delete(listener);
  };
}

export function publishAssistNav(partial: Partial<AssistNavState> & Pick<AssistNavState, 'active'>): AssistNavState {
  current = {
    ...current,
    ...partial,
    active: partial.active,
  };
  listeners.forEach((listener) => listener(current));
  return current;
}

export function clearAssistNav(): AssistNavState {
  current = IDLE;
  listeners.forEach((listener) => listener(current));
  return current;
}
