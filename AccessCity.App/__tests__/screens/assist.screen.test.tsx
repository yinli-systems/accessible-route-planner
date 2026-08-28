import { fireEvent, render, waitFor } from '@testing-library/react-native';
import * as Speech from 'expo-speech';
import * as ImagePicker from 'expo-image-picker';

import AssistScreen from '@/app/(tabs)/assist';
import { AssistDescribeUnavailableError } from '@/services/assistDescribe.service';
import { clearAssistNav, publishAssistNav } from '@/services/assistSession';
import { clearSpeechQueue, queuedPhrases } from '@/services/assistSpeech';

jest.mock('@/services/assistDescribe.service', () => {
  const actual = jest.requireActual('@/services/assistDescribe.service');
  return {
    ...actual,
    describeWithLocalVlm: jest.fn(),
  };
});

import { describeWithLocalVlm } from '@/services/assistDescribe.service';

describe('AssistScreen', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    clearSpeechQueue();
    clearAssistNav();
  });

  it('switches sensory modes without using pejorative labels', () => {
    const { getByLabelText, queryByText } = render(<AssistScreen />);

    expect(getByLabelText("What's around me")).toBeTruthy();
    expect(getByLabelText('Read signs')).toBeTruthy();
    expect(getByLabelText('Speak this phrase')).toBeTruthy();
    expect(queryByText('哑巴')).toBeNull();

    fireEvent.press(getByLabelText('Non-speaking / d/Deaf / Hard of hearing'));
    expect(getByLabelText('Non-speaking / d/Deaf / Hard of hearing').props.accessibilityState).toEqual(
      expect.objectContaining({ selected: true }),
    );
  });

  it('states the frozen honesty claims on screen', () => {
    const { getByTestId, getByText, getAllByText, queryByText } = render(<AssistScreen />);

    expect(getByTestId('assist-what-this-is-not')).toBeTruthy();
    expect(getByTestId('assist-clinical-trial')).toBeTruthy();
    expect(getAllByText(/Not a clinical trial \/ not tested with BLV testers yet/i).length).toBeGreaterThan(0);
    expect(getByTestId('assist-vlm-wait')).toBeTruthy();
    expect(getByText(/wait several seconds on a local model/i)).toBeTruthy();
    expect(getByText(/not a streaming obstacle radar/i)).toBeTruthy();
    expect(getAllByText(/white cane or guide dog remains primary/i).length).toBeGreaterThan(0);
    expect(getByText(/Not a live obstacle radar/)).toBeTruthy();
    expect(getByText(/Not a sign-language avatar/)).toBeTruthy();
    expect(getByText(/Not spatial audio/)).toBeTruthy();
    expect(queryByText(/tested with blind users/i)).toBeNull();
    expect(queryByText(/completion %/i)).toBeNull();
  });

  it('takes one photo at a time instead of a camera loop', async () => {
    let releaseCamera: (value: unknown) => void = () => undefined;
    const cameraGate = new Promise((resolve) => {
      releaseCamera = resolve;
    });
    jest.mocked(ImagePicker.requestCameraPermissionsAsync).mockResolvedValue({ status: 'granted' } as never);
    jest.mocked(ImagePicker.launchCameraAsync).mockReturnValueOnce(cameraGate as never);

    const { getByLabelText } = render(<AssistScreen />);
    fireEvent.press(getByLabelText("What's around me"));
    fireEvent.press(getByLabelText("What's around me"));

    await waitFor(() => {
      expect(ImagePicker.launchCameraAsync).toHaveBeenCalledTimes(1);
    });

    releaseCamera({ canceled: true, assets: [] });
  });

  it('queues Speak for me through TTS', async () => {
    const { getByLabelText } = render(<AssistScreen />);

    fireEvent.press(getByLabelText('Hello'));

    await waitFor(() => {
      expect(Speech.speak).toHaveBeenCalled();
    });
    expect(queuedPhrases().join(' ')).toContain('using this phone to speak');
  });

  it('falls back to route speech when the local VLM is down', async () => {
    jest.mocked(ImagePicker.launchCameraAsync).mockResolvedValueOnce({
      canceled: false,
      assets: [{ uri: 'file://frame.jpg', base64: 'aaaa' }],
    } as never);
    jest.mocked(describeWithLocalVlm).mockRejectedValueOnce(new AssistDescribeUnavailableError());
    publishAssistNav({
      active: true,
      destination: 'New Street',
      instruction: 'Turn left onto Bristol Road. Shop on your left.',
      streetName: 'Bristol Road',
      distanceLabel: '40 m',
      turn: 'left',
      stepIndex: 0,
      stepCount: 2,
    });

    const { getByLabelText, findByText } = render(<AssistScreen />);

    fireEvent.press(getByLabelText("What's around me"));

    expect(await findByText('Describe is local — start the VLM server')).toBeTruthy();
    await waitFor(() => {
      expect(Speech.speak).toHaveBeenCalledWith(
        expect.stringContaining('Bristol Road'),
        expect.any(Object),
      );
    });
  });
});
