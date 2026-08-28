import React, { useState, useEffect } from "react";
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
  Pressable,
  Alert,
  Linking,
} from "react-native";
import { SafeAreaView } from 'react-native-safe-area-context';
import Animated from "react-native-reanimated";
import { router } from "expo-router";
import { useAuth } from "@/context/AuthContext";
import { authService } from "@/services/auth.service";
import { ErrorMessage } from "@/components/ErrorMessage";
import { useFormAnimation } from "@/hooks/use-form-animation";
import { AppTheme } from "@/constants/theme";

const webInputFocus =
  Platform.OS === 'web'
    ? {
        outlineWidth: AppTheme.layout.focusRingWidth,
        outlineColor: AppTheme.color.focusRing,
        outlineStyle: 'solid' as const,
      }
    : null;

export default function AuthScreen() {
  const [isSignup, setIsSignup] = useState(false);
  const [isForgot, setIsForgot] = useState(false);
  const [fullName, setFullName] = useState("");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [isEmailFocused, setIsEmailFocused] = useState(false);
  const [isPasswordFocused, setIsPasswordFocused] = useState(false);
  const [isNameFocused, setIsNameFocused] = useState(false);

  const { signIn, signUp, isAuthenticated } = useAuth();
  const { shake, shakeStyle } = useFormAnimation();

  useEffect(() => {
    if (isAuthenticated) {
      router.replace("/(tabs)/map");
    }
  }, [isAuthenticated]);

  const clearFeedback = () => {
    setError(null);
    setSuccessMsg(null);
  };

  const handleSocialAuth = (provider: string) => {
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
          `${provider} auth`,
          error?.message || "OAuth is not configured for this build yet. Use email and password to continue."
        );
      }
    })();
  };

  const handleContactSupport = () => {
    void Linking.openURL('mailto:support@accesscity.app?subject=AccessCity%20support').catch(() => {
      Alert.alert('Support', 'Sign in and open Profile > Help & Support to send a request.');
    });
  };

  const handleSubmit = async () => {
    setError(null);
    setSuccessMsg(null);

    if (isForgot) {
      if (!email) {
        setError("Please enter your email address");
        shake();
        return;
      }
      setIsSubmitting(true);
      try {
        await authService.forgotPassword(email);
        setSuccessMsg("If your email is registered, you will receive a reset token.");
      } catch (err: any) {
        setError(err.message || "Something went wrong. Please try again.");
      } finally {
        setIsSubmitting(false);
      }
      return;
    }

    if (!email || !password || (isSignup && !fullName)) {
      setError("Please fill in all mandatory fields");
      shake();
      return;
    }

    setIsSubmitting(true);
    try {
      if (isSignup) {
        await signUp(email, password, fullName);
      } else {
        await signIn(email, password);
      }
      router.replace("/(tabs)/map");
    } catch (err: any) {
      setError(err.message || "Failed to authenticate. Please try again.");
      shake();
    } finally {
      setIsSubmitting(false);
    }
  };

  return (
    <View style={styles.mainContainer}>
      <StatusBar barStyle="dark-content" />

      <SafeAreaView style={styles.safeArea}>
        <KeyboardAvoidingView
          behavior={Platform.OS === "ios" ? "padding" : undefined}
          style={{ flex: 1 }}
        >
          <ScrollView
            contentContainerStyle={styles.scrollContent}
            showsVerticalScrollIndicator={false}
            keyboardShouldPersistTaps="handled"
          >
            <View style={styles.header}>
              <Text style={styles.title} accessibilityRole="header">
                AccessCity
              </Text>
              <Text style={styles.subtitle}>
                Navigate your world with confidence
              </Text>
            </View>

            <Animated.View style={[styles.formPanel, shakeStyle]}>
              {!isForgot ? (
                <>
                  <View style={styles.tabRow} accessibilityRole="tablist">
                    <Pressable
                      testID="index-auth-login-tab"
                      accessibilityRole="tab"
                      accessibilityState={{ selected: !isSignup }}
                      accessibilityLabel="Log In"
                      style={[styles.tab, !isSignup && styles.tabActive]}
                      onPress={() => {
                        setIsSignup(false);
                        clearFeedback();
                      }}
                    >
                      <Text style={[styles.tabText, !isSignup && styles.tabTextActive]}>Log In</Text>
                    </Pressable>
                    <Pressable
                      testID="index-auth-signup-tab"
                      accessibilityRole="tab"
                      accessibilityState={{ selected: isSignup }}
                      accessibilityLabel="Sign Up"
                      style={[styles.tab, isSignup && styles.tabActive]}
                      onPress={() => {
                        setIsSignup(true);
                        clearFeedback();
                      }}
                    >
                      <Text style={[styles.tabText, isSignup && styles.tabTextActive]}>Sign Up</Text>
                    </Pressable>
                  </View>

                  <View style={styles.form}>
                    {isSignup && (
                      <View style={styles.fieldGroup}>
                        <Text style={styles.inputLabel}>Full name</Text>
                        <TextInput
                          placeholder="Full Name"
                          placeholderTextColor={AppTheme.color.textSubtle}
                        style={[styles.input, isNameFocused && styles.inputFocused, isNameFocused && webInputFocus]}
                          value={fullName}
                          onChangeText={setFullName}
                          onFocus={() => setIsNameFocused(true)}
                          onBlur={() => setIsNameFocused(false)}
                          accessibilityLabel="Full name"
                        />
                      </View>
                    )}

                    <View style={styles.fieldGroup}>
                      <Text style={styles.inputLabel}>Email</Text>
                      <TextInput
                        placeholder="Email Address"
                        placeholderTextColor={AppTheme.color.textSubtle}
                        keyboardType="email-address"
                        autoCapitalize="none"
                        autoComplete="email"
                        style={[styles.input, isEmailFocused && styles.inputFocused, isEmailFocused && webInputFocus]}
                        value={email}
                        onChangeText={setEmail}
                        onFocus={() => setIsEmailFocused(true)}
                        onBlur={() => setIsEmailFocused(false)}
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
                        style={[styles.input, isPasswordFocused && styles.inputFocused, isPasswordFocused && webInputFocus]}
                        value={password}
                        onChangeText={setPassword}
                        onFocus={() => setIsPasswordFocused(true)}
                        onBlur={() => setIsPasswordFocused(false)}
                        accessibilityLabel="Password"
                      />
                    </View>

                    <ErrorMessage visible={!!error} message={error ?? undefined} />

                    <TouchableOpacity
                      onPress={() => {
                        setIsForgot(true);
                        setError(null);
                        setSuccessMsg(null);
                      }}
                      style={styles.forgotBtn}
                      accessibilityRole="button"
                      accessibilityLabel="Forgot Password?"
                    >
                      <Text style={styles.forgotText}>Forgot Password?</Text>
                    </TouchableOpacity>

                    <TouchableOpacity
                      testID="index-auth-submit"
                      accessibilityRole="button"
                      accessibilityLabel="Continue"
                      activeOpacity={0.85}
                      onPress={handleSubmit}
                      disabled={isSubmitting}
                      style={styles.mainBtn}
                    >
                      {isSubmitting ? (
                        <ActivityIndicator color={AppTheme.color.textInverse} />
                      ) : (
                        <Text style={styles.mainBtnText}>Continue</Text>
                      )}
                    </TouchableOpacity>

                    <Text style={styles.orText}>or</Text>

                    <View style={styles.socialColumn}>
                      <TouchableOpacity
                        style={styles.socialBtn}
                        onPress={() => handleSocialAuth("Google")}
                        accessibilityRole="button"
                        accessibilityLabel="Continue with Google"
                      >
                        <Text style={styles.socialBtnText}>Continue with Google</Text>
                      </TouchableOpacity>
                      <TouchableOpacity
                        style={styles.socialBtn}
                        onPress={() => handleSocialAuth("Apple")}
                        accessibilityRole="button"
                        accessibilityLabel="Continue with Apple"
                      >
                        <Text style={styles.socialBtnText}>Continue with Apple</Text>
                      </TouchableOpacity>
                    </View>
                  </View>
                </>
              ) : (
                <View style={styles.form}>
                  <Text style={styles.forgotHeaderTitle}>Reset password</Text>
                  <Text style={styles.forgotSubtitle}>
                    Enter your email and we&apos;ll send a reset token.
                  </Text>

                  <View style={styles.fieldGroup}>
                    <Text style={styles.inputLabel}>Email</Text>
                    <TextInput
                      placeholder="Email Address"
                      placeholderTextColor={AppTheme.color.textSubtle}
                      keyboardType="email-address"
                      autoCapitalize="none"
                      autoComplete="email"
                      style={[styles.input, isEmailFocused && styles.inputFocused, isEmailFocused && webInputFocus]}
                      value={email}
                      onChangeText={setEmail}
                      onFocus={() => setIsEmailFocused(true)}
                      onBlur={() => setIsEmailFocused(false)}
                      accessibilityLabel="Email address"
                    />
                  </View>

                  {successMsg && (
                    <Text style={styles.successText}>{successMsg}</Text>
                  )}

                  <ErrorMessage visible={!!error} message={error ?? undefined} />

                  <TouchableOpacity
                    accessibilityRole="button"
                    accessibilityLabel="Send Reset Link"
                    activeOpacity={0.85}
                    onPress={handleSubmit}
                    disabled={isSubmitting}
                    style={styles.mainBtn}
                  >
                    {isSubmitting ? (
                      <ActivityIndicator color={AppTheme.color.textInverse} />
                    ) : (
                      <Text style={styles.mainBtnText}>Send Reset Link</Text>
                    )}
                  </TouchableOpacity>

                  <TouchableOpacity
                    onPress={() => {
                      setIsForgot(false);
                      setError(null);
                      setSuccessMsg(null);
                    }}
                    style={styles.backBtn}
                    accessibilityRole="button"
                    accessibilityLabel="Back to Login"
                  >
                    <Text style={styles.backBtnText}>Back to Login</Text>
                  </TouchableOpacity>
                </View>
              )}
            </Animated.View>

            <View style={styles.footer}>
              <Text style={styles.footerText}>Need help? </Text>
              <TouchableOpacity
                accessibilityRole="link"
                accessibilityLabel="Contact Support"
                onPress={handleContactSupport}
                style={styles.footerHit}
              >
                <Text style={styles.footerLink}>Contact Support</Text>
              </TouchableOpacity>
            </View>
          </ScrollView>
        </KeyboardAvoidingView>
      </SafeAreaView>
    </View>
  );
}

const styles = StyleSheet.create({
  mainContainer: {
    flex: 1,
    backgroundColor: AppTheme.color.background,
  },
  safeArea: {
    flex: 1,
  },
  scrollContent: {
    flexGrow: 1,
    paddingHorizontal: 24,
    paddingBottom: 40,
    alignItems: "center",
  },
  header: {
    alignItems: "flex-start",
    width: "100%",
    maxWidth: AppTheme.layout.maxFormWidth,
    marginTop: 48,
    marginBottom: 36,
  },
  title: {
    ...AppTheme.type.displayTitle,
    color: AppTheme.color.ink,
  },
  subtitle: {
    ...AppTheme.type.body,
    color: AppTheme.color.textMuted,
    marginTop: 8,
  },
  formPanel: {
    width: "100%",
    maxWidth: AppTheme.layout.maxFormWidth,
  },
  tabRow: {
    flexDirection: "row",
    gap: 24,
    marginBottom: 28,
  },
  tab: {
    minHeight: AppTheme.layout.minTouchTarget,
    justifyContent: "center",
    borderBottomWidth: 2,
    borderBottomColor: "transparent",
  },
  tabActive: {
    borderBottomColor: AppTheme.color.ink,
  },
  tabText: {
    ...AppTheme.type.cardTitle,
    fontWeight: '500',
    color: AppTheme.color.textMuted,
  },
  tabTextActive: {
    color: AppTheme.color.ink,
    fontWeight: '600',
  },
  form: {
    gap: AppTheme.space.lg,
  },
  forgotHeaderTitle: {
    ...AppTheme.type.screenTitle,
    color: AppTheme.color.ink,
  },
  forgotSubtitle: {
    ...AppTheme.type.body,
    color: AppTheme.color.textMuted,
    marginBottom: 4,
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
  forgotBtn: {
    alignSelf: "flex-start",
    minHeight: AppTheme.layout.minTouchTarget,
    justifyContent: "center",
  },
  forgotText: {
    ...AppTheme.type.body,
    color: AppTheme.color.text,
    fontWeight: "600",
  },
  mainBtn: {
    marginTop: AppTheme.space.sm,
    minHeight: AppTheme.layout.ctaHeight,
    borderRadius: AppTheme.radius.md,
    backgroundColor: AppTheme.color.ink,
    alignItems: "center",
    justifyContent: "center",
    paddingHorizontal: AppTheme.space.xl,
  },
  mainBtnText: {
    ...AppTheme.type.button,
    color: AppTheme.color.textInverse,
  },
  backBtn: {
    minHeight: AppTheme.layout.minTouchTarget,
    alignItems: "center",
    justifyContent: "center",
  },
  backBtnText: {
    ...AppTheme.type.body,
    color: AppTheme.color.textMuted,
    fontWeight: "600",
  },
  successText: {
    ...AppTheme.type.body,
    color: AppTheme.color.accent,
    fontWeight: "600",
  },
  orText: {
    ...AppTheme.type.caption,
    textAlign: "center",
    color: AppTheme.color.textSubtle,
    marginTop: AppTheme.space.xs,
  },
  socialColumn: {
    gap: AppTheme.space.xs,
  },
  socialBtn: {
    minHeight: AppTheme.layout.minTouchTarget,
    alignItems: "center",
    justifyContent: "center",
    backgroundColor: "transparent",
  },
  socialBtnText: {
    ...AppTheme.type.button,
    color: AppTheme.color.text,
  },
  footer: {
    marginTop: AppTheme.space.xxxl,
    flexDirection: "row",
    justifyContent: "center",
    alignItems: "center",
  },
  footerHit: {
    minHeight: AppTheme.layout.minTouchTarget,
    justifyContent: "center",
  },
  footerText: {
    ...AppTheme.type.meta,
    color: AppTheme.color.textMuted,
  },
  footerLink: {
    ...AppTheme.type.meta,
    color: AppTheme.color.ink,
    fontWeight: "600",
  },
});
