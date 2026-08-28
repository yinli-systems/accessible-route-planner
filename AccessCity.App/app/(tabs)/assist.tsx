import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  AccessibilityInfo,
  ActivityIndicator,
  Linking,
  Platform,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  TouchableOpacity,
  View,
} from 'react-native';
import { SafeAreaView } from 'react-native-safe-area-context';
import * as ImagePicker from 'expo-image-picker';

import { NextTurnCard } from '@/components/Assist/NextTurnCard';
import { useColorScheme } from '@/hooks/use-color-scheme';
import { AppTheme } from '@/constants/theme';
import {
  ASSIST_WHAT_THIS_IS_NOT,
  CANE_GUIDE_DOG_PRIMARY,
  CLINICAL_TRIAL_DISCLAIMER,
  VLM_ON_DEMAND_WAIT,
} from '@/constants/assistClaims';
import {
  AssistDescribeUnavailableError,
  describeWithLocalVlm,
  type AssistDescribeMode,
} from '@/services/assistDescribe.service';
import { fallbackGuidanceUtterance } from '@/services/assistGuidance';
import { playNavHaptic } from '@/services/assistHaptics';
import { getAssistNavState, subscribeAssistNav, type AssistNavState } from '@/services/assistSession';
import {
  SPEAK_FOR_ME_PHRASES,
  clearSpeechQueue,
  speakEnGb,
  stopSpeaking,
} from '@/services/assistSpeech';
import {
  SENSORY_MODE_COPY,
  loadSensoryMode,
  saveSensoryMode,
  shouldSpeak,
  type SensoryMode,
} from '@/services/sensoryMode';

const EMERGENCY_SMS_URL = 'https://www.emergencysms.org.uk/';
const RELAY_UK_URL = 'https://www.relayuk.bt.com/';

type AssistPalette = {
  background: string;
  surface: string;
  text: string;
  muted: string;
  accent: string;
  border: string;
  primary: string;
  inverse: string;
  dangerSoft: string;
  danger: string;
};

function paletteFor(scheme: 'light' | 'dark' | null | undefined): AssistPalette {
  if (scheme === 'dark') {
    return {
      background: '#12100C',
      surface: '#1C1914',
      text: '#F6F1E6',
      muted: '#C4BCAF',
      accent: '#7EC58A',
      border: '#3A342C',
      primary: '#F6F1E6',
      inverse: '#12100C',
      dangerSoft: '#3A2018',
      danger: '#F0A090',
    };
  }
  return {
    background: AppTheme.color.background,
    surface: AppTheme.color.surface,
    text: AppTheme.color.text,
    muted: AppTheme.color.textMuted,
    accent: AppTheme.color.accent,
    border: AppTheme.color.border,
    primary: AppTheme.color.primary,
    inverse: AppTheme.color.textInverse,
    dangerSoft: AppTheme.color.dangerSoft,
    danger: AppTheme.color.danger,
  };
}

function isListenAvailable(): boolean {
  if (typeof globalThis === 'undefined') return false;
  const root = globalThis as typeof globalThis & {
    SpeechRecognition?: unknown;
    webkitSpeechRecognition?: unknown;
  };
  return Boolean(root.SpeechRecognition || root.webkitSpeechRecognition);
}

export default function AssistScreen() {
  const colorScheme = useColorScheme();
  const colors = paletteFor(colorScheme === 'dark' ? 'dark' : 'light');
  const [mode, setMode] = useState<SensoryMode>('standard');
  const [nav, setNav] = useState<AssistNavState>(getAssistNavState);
  const [caption, setCaption] = useState('');
  const [status, setStatus] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [typedPhrase, setTypedPhrase] = useState('');
  const [listenCaption, setListenCaption] = useState('');
  const [reduceMotion, setReduceMotion] = useState(false);
  const listenSupported = isListenAvailable();
  const describeInFlightRef = useRef(false);

  useEffect(() => {
    let cancelled = false;
    void loadSensoryMode().then((next) => {
      if (!cancelled) setMode(next);
    });
    const unsubscribe = subscribeAssistNav(setNav);
    AccessibilityInfo.isReduceMotionEnabled?.().then((value) => {
      if (!cancelled && value) setReduceMotion(true);
    });
    const subscription = AccessibilityInfo.addEventListener?.(
      'reduceMotionChanged',
      (value: boolean) => setReduceMotion(Boolean(value)),
    );
    return () => {
      cancelled = true;
      unsubscribe();
      subscription?.remove?.();
    };
  }, []);

  const announce = useCallback(async (text: string, speak: boolean) => {
    setCaption(text);
    AccessibilityInfo.announceForAccessibility(text);
    if (speak) {
      await speakEnGb(text, { onChunk: setCaption });
    }
  }, []);

  const chooseMode = useCallback(async (next: SensoryMode) => {
    setMode(next);
    await saveSensoryMode(next);
    const copy = SENSORY_MODE_COPY[next];
    const spoken = `${copy.label}. ${copy.shortLabel}.`;
    if (shouldSpeak(next)) {
      await announce(spoken, true);
    } else {
      setCaption(spoken);
    }
  }, [announce]);

  const captureAndDescribe = useCallback(async (describeMode: AssistDescribeMode) => {
    if (describeInFlightRef.current) return;
    describeInFlightRef.current = true;
    setError(null);
    setStatus('One photo — this can take several seconds.');
    setBusy(true);
    stopSpeaking();
    try {
      const permission = await ImagePicker.requestCameraPermissionsAsync();
      if (permission.status !== 'granted') {
        setError('Camera needs permission');
        setStatus(null);
        return;
      }

      const photo = await ImagePicker.launchCameraAsync({
        mediaTypes: ImagePicker.MediaTypeOptions.Images,
        quality: 0.55,
        base64: true,
        exif: false,
      });
      if (photo.canceled || !photo.assets?.[0]) {
        setStatus(null);
        return;
      }

      const imageBase64 = photo.assets[0].base64;
      if (!imageBase64) {
        setError('Camera needs permission');
        setStatus(null);
        return;
      }

      const result = await describeWithLocalVlm({
        imageBase64,
        mode: describeMode,
        currentStep: nav.active ? nav.instruction : null,
      });
      const spoken = result.abstain
        ? result.utterance
        : [result.utterance, result.clock ? `At ${result.clock}.` : '', result.hazard ? `Caution: ${result.hazard}.` : '']
            .filter(Boolean)
            .join(' ');
      if (result.hazard) {
        void playNavHaptic('hazard');
      }
      await announce(spoken, shouldSpeak(mode));
      setStatus(null);
    } catch (caught) {
      const fallback = fallbackGuidanceUtterance(nav.active ? nav.instruction : null);
      if (caught instanceof AssistDescribeUnavailableError) {
        setError('Describe is local — start the VLM server');
      } else {
        setError('Describe is local — start the VLM server');
      }
      await announce(fallback, shouldSpeak(mode));
      setStatus(null);
    } finally {
      describeInFlightRef.current = false;
      setBusy(false);
    }
  }, [announce, mode, nav.active, nav.instruction]);

  const speakPhrase = useCallback(async (text: string) => {
    const phrase = text.trim();
    if (!phrase) return;
    setError(null);
    clearSpeechQueue();
    await announce(phrase, true);
  }, [announce]);

  const listenToOthers = useCallback(() => {
    const root = globalThis as typeof globalThis & {
      SpeechRecognition?: new () => {
        lang: string;
        interimResults: boolean;
        onresult: ((event: { results: ArrayLike<ArrayLike<{ transcript: string }>> }) => void) | null;
        onerror: (() => void) | null;
        onend: (() => void) | null;
        start: () => void;
        stop: () => void;
      };
      webkitSpeechRecognition?: new () => {
        lang: string;
        interimResults: boolean;
        onresult: ((event: { results: ArrayLike<ArrayLike<{ transcript: string }>> }) => void) | null;
        onerror: (() => void) | null;
        onend: (() => void) | null;
        start: () => void;
        stop: () => void;
      };
    };
    const Ctor = root.SpeechRecognition || root.webkitSpeechRecognition;
    if (!Ctor) {
      setError('Listen to others needs web speech on this browser.');
      return;
    }
    const recognition = new Ctor();
    recognition.lang = 'en-GB';
    recognition.interimResults = true;
    recognition.onresult = (event) => {
      const last = event.results[event.results.length - 1];
      const transcript = last?.[0]?.transcript?.trim();
      if (transcript) setListenCaption(transcript);
    };
    recognition.onerror = () => setError('Could not hear speech. Try again in a quieter place.');
    recognition.start();
  }, []);

  const styles = makeStyles(colors, reduceMotion);
  const audioFirst = mode === 'blv';

  return (
    <SafeAreaView style={styles.safe} testID="assist-screen">
      <ScrollView
        contentContainerStyle={styles.content}
        keyboardShouldPersistTaps="handled"
        accessibilityLabel="Assist"
      >
        <Text maxFontSizeMultiplier={1.8} style={styles.title} accessibilityRole="header">
          Assist
        </Text>
        <Text maxFontSizeMultiplier={1.8} style={styles.disclaimer} testID="assist-clinical-trial">
          {CLINICAL_TRIAL_DISCLAIMER}
        </Text>

        <View accessibilityRole="tablist" style={styles.modeRow}>
          {(['blv', 'deaf_mute', 'standard'] as SensoryMode[]).map((item) => {
            const selected = mode === item;
            return (
              <TouchableOpacity
                key={item}
                accessibilityRole="tab"
                accessibilityState={{ selected }}
                accessibilityLabel={SENSORY_MODE_COPY[item].shortLabel}
                accessibilityHint={SENSORY_MODE_COPY[item].description}
                onPress={() => void chooseMode(item)}
                style={[styles.modeToggle, selected && styles.modeToggleSelected]}
                testID={`assist-mode-${item}`}
              >
                <Text style={[styles.modeToggleText, selected && styles.modeToggleTextSelected]}>
                  {SENSORY_MODE_COPY[item].label}
                </Text>
              </TouchableOpacity>
            );
          })}
        </View>

        {nav.active ? (
          <NextTurnCard
            turn={nav.turn}
            instruction={nav.instruction}
            streetName={nav.streetName}
            distanceLabel={nav.distanceLabel}
            highContrast={mode !== 'standard' || colorScheme === 'dark'}
          />
        ) : (
          <Text style={styles.emptyRoute}>Plan a route on Map.</Text>
        )}

        <TouchableOpacity
          accessibilityRole="button"
          accessibilityLabel="What's around me"
          accessibilityHint="Takes one photo, waits several seconds on a local model, then describes. Not a live camera loop. A white cane or guide dog remains primary."
          onPress={() => void captureAndDescribe('scene')}
          disabled={busy}
          style={[styles.primaryButton, audioFirst && styles.primaryButtonHuge]}
          testID="assist-whats-around"
        >
          {busy ? (
            <ActivityIndicator color={colors.inverse} />
          ) : (
            <Text maxFontSizeMultiplier={1.8} style={styles.primaryButtonText}>
              What’s around me
            </Text>
          )}
        </TouchableOpacity>

        <TouchableOpacity
          accessibilityRole="button"
          accessibilityLabel="Read signs"
          accessibilityHint="Takes one photo, waits several seconds on a local model, then reads printed text. Not a live camera loop."
          onPress={() => void captureAndDescribe('ocr')}
          disabled={busy}
          style={styles.secondaryButton}
          testID="assist-read-signs"
        >
          <Text maxFontSizeMultiplier={1.8} style={styles.secondaryButtonText}>
            Read signs
          </Text>
        </TouchableOpacity>

        <Text style={styles.disclaimer} testID="assist-vlm-wait">
          {VLM_ON_DEMAND_WAIT}
        </Text>

        {status ? (
          <Text accessibilityLiveRegion="polite" style={styles.status}>
            {status}
          </Text>
        ) : null}
        {error ? (
          <Text accessibilityLiveRegion="polite" style={styles.error}>
            {error}
          </Text>
        ) : null}

        <View
          accessibilityLiveRegion="polite"
          accessibilityLabel={caption ? `Caption: ${caption}` : 'Caption'}
          style={styles.captionCard}
        >
          <Text style={styles.captionLabel}>Caption</Text>
          <Text maxFontSizeMultiplier={1.8} style={styles.captionText}>
            {caption || 'Spoken words will appear here.'}
          </Text>
        </View>

        <Text maxFontSizeMultiplier={1.8} style={styles.sectionTitle}>
          Speak for me
        </Text>
        <Text style={styles.disclaimer}>
          Type or tap. Captions only — not a sign-language avatar.
        </Text>
        {SPEAK_FOR_ME_PHRASES.map((phrase) => (
          <TouchableOpacity
            key={phrase.id}
            accessibilityRole="button"
            accessibilityLabel={phrase.label}
            onPress={() => void speakPhrase(phrase.text)}
            style={styles.phraseButton}
            testID={`assist-phrase-${phrase.id}`}
          >
            <Text style={styles.phraseButtonText}>{phrase.label}</Text>
          </TouchableOpacity>
        ))}
        <TextInput
          value={typedPhrase}
          onChangeText={setTypedPhrase}
          placeholder="Type a phrase"
          placeholderTextColor={colors.muted}
          accessibilityLabel="Type a phrase for Speak for me"
          style={styles.input}
          testID="assist-speak-input"
        />
        <TouchableOpacity
          accessibilityRole="button"
          accessibilityLabel="Speak this phrase"
          onPress={() => void speakPhrase(typedPhrase)}
          style={styles.secondaryButton}
          testID="assist-speak-for-me"
        >
          <Text style={styles.secondaryButtonText}>Speak this phrase</Text>
        </TouchableOpacity>

        {listenSupported ? (
          <TouchableOpacity
            accessibilityRole="button"
            accessibilityLabel="Listen to others"
            onPress={listenToOthers}
            style={styles.secondaryButton}
          >
            <Text style={styles.secondaryButtonText}>Listen to others</Text>
          </TouchableOpacity>
        ) : null}
        {listenCaption ? (
          <Text accessibilityLiveRegion="polite" style={styles.captionText}>
            {listenCaption}
          </Text>
        ) : null}

        <View style={styles.emergencyCard}>
          <Text maxFontSizeMultiplier={1.8} style={styles.sectionTitle}>
            Emergency (UK)
          </Text>
          <Text style={styles.disclaimer}>
            This app does not send 999. Register for emergencySMS, then text 999.
          </Text>
          <TouchableOpacity
            accessibilityRole="link"
            accessibilityLabel="How to register for 999 SMS"
            onPress={() => void Linking.openURL(EMERGENCY_SMS_URL)}
            style={styles.phraseButton}
          >
            <Text style={styles.phraseButtonText}>How to register for 999 SMS</Text>
          </TouchableOpacity>
          <TouchableOpacity
            accessibilityRole="link"
            accessibilityLabel="Relay UK 18000"
            onPress={() => void Linking.openURL(RELAY_UK_URL)}
            style={styles.phraseButton}
          >
            <Text style={styles.phraseButtonText}>Relay UK 18000</Text>
          </TouchableOpacity>
        </View>

        <View style={styles.honestyCard} testID="assist-what-this-is-not">
          <Text maxFontSizeMultiplier={1.8} style={styles.sectionTitle}>
            What this is not
          </Text>
          {ASSIST_WHAT_THIS_IS_NOT.map((claim) => (
            <Text key={claim.id} style={styles.disclaimer}>
              {claim.title}. {claim.body}
            </Text>
          ))}
        </View>

        <Text style={styles.footnote} testID="assist-footer-disclaimer">
          {CANE_GUIDE_DOG_PRIMARY} Haptics: two taps left, three right, pulse for hazard.
        </Text>
        {Platform.OS === 'web' ? (
          <Text style={styles.footnote}>
            On the web, describe uses your camera or a photo you choose.
          </Text>
        ) : null}
      </ScrollView>
    </SafeAreaView>
  );
}

function makeStyles(colors: AssistPalette, _reduceMotion: boolean) {
  return StyleSheet.create({
    safe: {
      flex: 1,
      backgroundColor: colors.background,
    },
    content: {
      paddingHorizontal: AppTheme.space.xl,
      paddingTop: AppTheme.space.xl,
      paddingBottom: 120,
      maxWidth: 560,
      width: '100%',
      alignSelf: 'center',
      gap: AppTheme.space.md,
    },
    title: {
      color: colors.text,
      ...AppTheme.type.displayTitle,
    },
    disclaimer: {
      color: colors.muted,
      ...AppTheme.type.meta,
    },
    modeRow: {
      flexDirection: 'row',
      flexWrap: 'wrap',
      gap: AppTheme.space.lg,
      marginTop: AppTheme.space.sm,
    },
    modeToggle: {
      minHeight: AppTheme.layout.minTouchTarget,
      minWidth: AppTheme.layout.minTouchTarget,
      justifyContent: 'center',
      borderBottomWidth: 2,
      borderBottomColor: 'transparent',
    },
    modeToggleSelected: {
      borderBottomColor: colors.text,
    },
    modeToggleText: {
      ...AppTheme.type.cardTitle,
      fontWeight: '500',
      color: colors.muted,
    },
    modeToggleTextSelected: {
      color: colors.text,
      fontWeight: '600',
    },
    emptyRoute: {
      color: colors.muted,
      ...AppTheme.type.body,
      paddingVertical: AppTheme.space.sm,
    },
    primaryButton: {
      minHeight: 104,
      borderRadius: AppTheme.radius.lg,
      backgroundColor: colors.primary,
      alignItems: 'center',
      justifyContent: 'center',
      paddingHorizontal: AppTheme.space.lg,
      marginTop: AppTheme.space.sm,
    },
    primaryButtonHuge: {
      minHeight: 120,
    },
    primaryButtonText: {
      color: colors.inverse,
      fontSize: 28,
      lineHeight: 34,
      fontWeight: '600',
      textAlign: 'center',
    },
    secondaryButton: {
      minHeight: AppTheme.layout.ctaHeight,
      alignItems: 'center',
      justifyContent: 'center',
      paddingHorizontal: AppTheme.space.sm,
    },
    secondaryButtonText: {
      color: colors.text,
      ...AppTheme.type.headline,
    },
    status: {
      color: colors.muted,
      fontSize: 16,
      lineHeight: 22,
    },
    error: {
      color: colors.danger,
      backgroundColor: colors.dangerSoft,
      borderRadius: AppTheme.radius.md,
      padding: AppTheme.space.md,
      fontSize: 16,
      lineHeight: 22,
      overflow: 'hidden',
    },
    captionCard: {
      paddingVertical: AppTheme.space.md,
      minHeight: 96,
    },
    captionLabel: {
      color: colors.muted,
      ...AppTheme.type.label,
      marginBottom: 6,
    },
    captionText: {
      color: colors.text,
      ...AppTheme.type.headline,
    },
    sectionTitle: {
      color: colors.text,
      ...AppTheme.type.headline,
      marginTop: AppTheme.space.lg,
    },
    phraseButton: {
      minHeight: AppTheme.layout.minTouchTarget,
      justifyContent: 'center',
      borderBottomWidth: AppTheme.layout.hairline,
      borderBottomColor: colors.border,
    },
    phraseButtonText: {
      color: colors.text,
      ...AppTheme.type.body,
    },
    input: {
      minHeight: AppTheme.layout.inputHeight,
      borderWidth: AppTheme.layout.hairline,
      borderColor: colors.border,
      borderRadius: AppTheme.radius.md,
      backgroundColor: colors.surface,
      color: colors.text,
      ...AppTheme.type.body,
      paddingHorizontal: AppTheme.space.lg,
      paddingVertical: AppTheme.space.md,
    },
    emergencyCard: {
      marginTop: AppTheme.space.lg,
      gap: AppTheme.space.sm,
    },
    honestyCard: {
      marginTop: AppTheme.space.md,
      gap: AppTheme.space.sm,
    },
    footnote: {
      color: colors.muted,
      ...AppTheme.type.caption,
      marginTop: AppTheme.space.sm,
    },
  });
}
