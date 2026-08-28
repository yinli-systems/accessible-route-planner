import '@/instrumentation/sentry';
import { DarkTheme, DefaultTheme, Stack, ThemeProvider, usePathname, type ErrorBoundaryProps } from 'expo-router';
import { Pressable, StyleSheet, Text, View } from 'react-native';
import { StatusBar } from 'expo-status-bar';
import 'react-native-reanimated';

import { useColorScheme } from '@/hooks/use-color-scheme';
import { AuthProvider } from '@/context/AuthContext';
import { useSilenceTileAjaxErrors } from '@/components/MapView/silenceTileAjaxErrors';

export const unstable_settings = {
  // Landing/login must be the stack root. Anchoring `(tabs)` kept the Map
  // screen mounted on `/`, which fetched `/api/v1/tiles/0/0/0.pbf` and toasted
  // MapLibre AJAXError before the user signed in.
  initialRouteName: 'index',
};

function RootNavigation() {
  const colorScheme = useColorScheme();
  const pathname = usePathname();
  useSilenceTileAjaxErrors(pathname);

  return (
    <ThemeProvider value={colorScheme === 'dark' ? DarkTheme : DefaultTheme}>
      <Stack>
        <Stack.Screen name="index" options={{ headerShown: false }} />
        <Stack.Screen name="(tabs)" options={{ headerShown: false, freezeOnBlur: true }} />
        <Stack.Screen name="modal" options={{ presentation: 'modal', title: 'Modal' }} />
        <Stack.Screen name="login" options={{ headerShown: false }} />
        <Stack.Screen name="signup" options={{ headerShown: false }} />
      </Stack>
      <StatusBar style="auto" />
    </ThemeProvider>
  );
}

export default function RootLayout() {
  return (
    <AuthProvider>
      <RootNavigation />
    </AuthProvider>
  );
}

export function ErrorBoundary({ error, retry }: ErrorBoundaryProps) {
  return (
    <View style={styles.errorContainer} accessibilityRole="alert">
      <Text style={styles.errorTitle}>AccessCity needs a restart</Text>
      <Text style={styles.errorMessage}>
        {error.message || 'The app encountered an unexpected problem.'}
      </Text>
      <Pressable
        accessibilityRole="button"
        accessibilityLabel="Try again"
        onPress={retry}
        style={styles.retryButton}
      >
        <Text style={styles.retryText}>Try again</Text>
      </Pressable>
    </View>
  );
}

const styles = StyleSheet.create({
  errorContainer: {
    flex: 1,
    alignItems: 'center',
    justifyContent: 'center',
    padding: 24,
    gap: 12,
    backgroundColor: '#fffdf7',
  },
  errorTitle: {
    color: '#201e19',
    fontSize: 22,
    fontWeight: '800',
    textAlign: 'center',
  },
  errorMessage: {
    maxWidth: 420,
    color: '#625f56',
    fontSize: 15,
    lineHeight: 22,
    textAlign: 'center',
  },
  retryButton: {
    minHeight: 48,
    minWidth: 140,
    alignItems: 'center',
    justifyContent: 'center',
    borderRadius: 24,
    paddingHorizontal: 24,
    backgroundColor: '#201e19',
  },
  retryText: {
    color: '#fffdf7',
    fontSize: 15,
    fontWeight: '800',
  },
});
