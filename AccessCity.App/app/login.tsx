import React, { useState } from "react";
import {
  View,
  Text,
  TextInput,
  TouchableOpacity,
  StyleSheet,
  ScrollView,
  KeyboardAvoidingView,
  Platform,
  StatusBar,
  ActivityIndicator,
  Alert,
} from "react-native";
import { SafeAreaView } from 'react-native-safe-area-context';
import { Ionicons } from "@expo/vector-icons";
import Animated from "react-native-reanimated";
import { router } from "expo-router";
import { useAuth } from "@/context/AuthContext";
import { ErrorMessage } from "@/components/ErrorMessage";
import { useFormAnimation } from "@/hooks/use-form-animation";
import { authService } from "@/services/auth.service";
import { AppTheme } from "@/constants/theme";

const webInputFocus =
  Platform.OS === 'web'
    ? {
        outlineWidth: AppTheme.layout.focusRingWidth,
        outlineColor: AppTheme.color.focusRing,
        outlineStyle: 'solid' as const,
      }
    : null;

export default function LoginScreen() {
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [isAuthenticating, setIsAuthenticating] = useState(false);
  const [errorStatus, setErrorStatus] = useState<string | null>(null);
  const [isEmailFocused, setIsEmailFocused] = useState(false);
  const [isPasswordFocused, setIsPasswordFocused] = useState(false);

  const { signIn } = useAuth();
  const { shake, shakeStyle } = useFormAnimation();

  const handleSocialLogin = (provider: string) => {
    void (async () => {
      try {
        const redirectUri = Platform.OS === 'web' && typeof window !== 'undefined'
          ? `${window.location.origin}/login`
          : 'accesscity://auth/callback';
        const response = await authService.createOAuthAuthorizeUrl(provider.toLowerCase(), redirectUri);
        const WebBrowser = await import('expo-web-browser');
        await WebBrowser.openBrowserAsync(response.authorizationUrl);
      } catch (error: any) {
        Alert.alert(
          `${provider} login`,
          error?.message || "OAuth is not configured for this build yet. Use email and password to sign in."
        );
      }
    })();
  };

  const handleLogin = async () => {
    await authService.clearSession();

    setErrorStatus(null);
    if (!email || !password) {
      setErrorStatus("All fields are mandatory");
      shake();
      return;
    }

    setIsAuthenticating(true);
    try {
      await signIn(email, password);
      router.replace("/(tabs)/map");
    } catch (err: any) {
      setErrorStatus(err.message || "Invalid credentials. Please try again.");
      shake();
    } finally {
      setIsAuthenticating(false);
    }
  };

  return (
    <SafeAreaView style={styles.safeArea}>
      <StatusBar barStyle="dark-content" />
      <KeyboardAvoidingView
        behavior={Platform.OS === "ios" ? "padding" : "height"}
        style={{ flex: 1 }}
      >
        <ScrollView
          contentContainerStyle={styles.scrollContent}
          showsVerticalScrollIndicator={false}
          keyboardShouldPersistTaps="handled"
        >
          <View style={styles.container}>
            <TouchableOpacity
              style={styles.backButton}
              onPress={() => router.back()}
              accessibilityRole="button"
              accessibilityLabel="Back"
            >
              <Ionicons name="chevron-back" size={22} color={AppTheme.color.ink} />
            </TouchableOpacity>

            <View style={styles.header}>
              <Text style={styles.title} accessibilityRole="header">Welcome back</Text>
              <Text style={styles.subtitle}>Email and password to continue</Text>
            </View>

            <Animated.View style={shakeStyle}>
              <View style={styles.form}>
                <View style={styles.fieldGroup}>
                  <Text style={styles.inputLabel}>Email</Text>
                  <TextInput
                    placeholder="Email Address"
                    placeholderTextColor={AppTheme.color.textSubtle}
                    keyboardType="email-address"
                    autoCapitalize="none"
                    autoComplete="email"
                    value={email}
                    onChangeText={setEmail}
                    onFocus={() => setIsEmailFocused(true)}
                    onBlur={() => setIsEmailFocused(false)}
                    style={[styles.input, isEmailFocused && styles.inputFocused, isEmailFocused && webInputFocus]}
                    accessibilityLabel="Email address"
                  />
                </View>

                <View style={styles.fieldGroup}>
                  <Text style={styles.inputLabel}>Password</Text>
                  <TextInput
                    placeholder="Password"
                    placeholderTextColor={AppTheme.color.textSubtle}
                    secureTextEntry
                    autoComplete="password"
                    value={password}
                    onChangeText={setPassword}
                    onFocus={() => setIsPasswordFocused(true)}
                    onBlur={() => setIsPasswordFocused(false)}
                    style={[styles.input, isPasswordFocused && styles.inputFocused, isPasswordFocused && webInputFocus]}
                    accessibilityLabel="Password"
                  />
                </View>

                <ErrorMessage visible={!!errorStatus} message={errorStatus ?? undefined} />

                <TouchableOpacity
                  style={styles.forgotPasswordContainer}
                  onPress={() => router.push("/forgot-password")}
                  accessibilityRole="button"
                  accessibilityLabel="Forgot Password?"
                >
                  <Text style={styles.forgotPasswordText}>Forgot Password?</Text>
                </TouchableOpacity>

                <TouchableOpacity
                  accessibilityRole="button"
                  accessibilityLabel="Continue"
                  activeOpacity={0.85}
                  style={styles.mainButton}
                  onPress={handleLogin}
                  disabled={isAuthenticating}
                >
                  {isAuthenticating ? (
                    <ActivityIndicator color={AppTheme.color.textInverse} />
                  ) : (
                    <Text style={styles.mainButtonText}>Continue</Text>
                  )}
                </TouchableOpacity>
              </View>

              <Text style={styles.orText}>or</Text>

              <View style={styles.socialColumn}>
                <TouchableOpacity
                  style={styles.socialButton}
                  onPress={() => handleSocialLogin("Google")}
                  accessibilityRole="button"
                  accessibilityLabel="Continue with Google"
                >
                  <Text style={styles.socialButtonText}>Continue with Google</Text>
                </TouchableOpacity>
                <TouchableOpacity
                  style={styles.socialButton}
                  onPress={() => handleSocialLogin("Facebook")}
                  accessibilityRole="button"
                  accessibilityLabel="Continue with Facebook"
                >
                  <Text style={styles.socialButtonText}>Continue with Facebook</Text>
                </TouchableOpacity>
                <TouchableOpacity
                  style={styles.socialButton}
                  onPress={() => handleSocialLogin("Apple")}
                  accessibilityRole="button"
                  accessibilityLabel="Continue with Apple"
                >
                  <Text style={styles.socialButtonText}>Continue with Apple</Text>
                </TouchableOpacity>
              </View>
            </Animated.View>

            <View style={styles.footer}>
              <Text style={styles.footerText}>Don&apos;t have an account? </Text>
              <TouchableOpacity
                onPress={() => router.push("/signup")}
                accessibilityRole="button"
                accessibilityLabel="Sign Up"
                style={styles.footerHit}
              >
                <Text style={styles.footerLink}>Sign Up</Text>
              </TouchableOpacity>
            </View>
          </View>
        </ScrollView>
      </KeyboardAvoidingView>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safeArea: {
    flex: 1,
    backgroundColor: AppTheme.color.background,
  },
  scrollContent: {
    flexGrow: 1,
    alignItems: "center",
  },
  container: {
    flex: 1,
    width: "100%",
    maxWidth: AppTheme.layout.maxFormWidth,
    paddingHorizontal: 24,
    paddingTop: 12,
    paddingBottom: 40,
  },
  backButton: {
    width: AppTheme.layout.controlHeight,
    height: AppTheme.layout.controlHeight,
    borderRadius: AppTheme.radius.md,
    backgroundColor: AppTheme.color.surfaceSubtle,
    alignItems: "center",
    justifyContent: "center",
    marginBottom: AppTheme.space.lg,
  },
  header: {
    marginBottom: AppTheme.space.xxl,
  },
  title: {
    ...AppTheme.type.displayTitle,
    color: AppTheme.color.ink,
    marginBottom: AppTheme.space.sm,
  },
  subtitle: {
    ...AppTheme.type.body,
    color: AppTheme.color.textMuted,
  },
  form: {
    gap: AppTheme.space.lg,
  },
  fieldGroup: {
    gap: AppTheme.space.sm,
  },
  inputLabel: {
    ...AppTheme.type.label,
    color: AppTheme.color.text,
  },
  input: {
    minHeight: AppTheme.layout.inputHeight,
    ...AppTheme.type.body,
    color: AppTheme.color.text,
    backgroundColor: AppTheme.color.surface,
    borderWidth: AppTheme.layout.hairline,
    borderColor: AppTheme.color.border,
    borderRadius: AppTheme.radius.md,
    paddingHorizontal: AppTheme.space.lg,
    paddingVertical: AppTheme.space.md,
  },
  inputFocused: {
    borderColor: AppTheme.color.borderStrong,
  },
  forgotPasswordContainer: {
    alignSelf: "flex-start",
    minHeight: AppTheme.layout.minTouchTarget,
    justifyContent: "center",
  },
  forgotPasswordText: {
    ...AppTheme.type.body,
    color: AppTheme.color.text,
    fontWeight: "600",
  },
  mainButton: {
    marginTop: AppTheme.space.sm,
    minHeight: AppTheme.layout.ctaHeight,
    borderRadius: AppTheme.radius.md,
    backgroundColor: AppTheme.color.ink,
    alignItems: "center",
    justifyContent: "center",
    paddingHorizontal: AppTheme.space.xl,
  },
  mainButtonText: {
    ...AppTheme.type.button,
    color: AppTheme.color.textInverse,
  },
  orText: {
    ...AppTheme.type.caption,
    textAlign: "center",
    color: AppTheme.color.textSubtle,
    marginTop: AppTheme.space.xl,
    marginBottom: AppTheme.space.md,
  },
  socialColumn: {
    gap: AppTheme.space.xs,
  },
  socialButton: {
    minHeight: AppTheme.layout.minTouchTarget,
    alignItems: "center",
    justifyContent: "center",
    backgroundColor: "transparent",
  },
  socialButtonText: {
    ...AppTheme.type.button,
    color: AppTheme.color.text,
  },
  footer: {
    flexDirection: "row",
    justifyContent: "center",
    alignItems: "center",
    marginTop: AppTheme.space.xxxl,
  },
  footerHit: {
    minHeight: AppTheme.layout.minTouchTarget,
    justifyContent: "center",
  },
  footerText: {
    ...AppTheme.type.body,
    color: AppTheme.color.textMuted,
  },
  footerLink: {
    ...AppTheme.type.body,
    color: AppTheme.color.ink,
    fontWeight: "600",
  },
});
