import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";
import type { AuthStatus } from "../../shared/api/apiTypes";
import { authApi } from "./authApi";

type AuthContextValue = {
  status: AuthStatus | null;
  loading: boolean;
  setup: (password: string) => Promise<void>;
  login: (password: string) => Promise<void>;
  logout: () => Promise<void>;
};

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [status, setStatus] = useState<AuthStatus | null>(null);
  const [loading, setLoading] = useState(true);

  const refreshStatus = useCallback(async () => {
    try {
      setStatus(await authApi.status());
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => { void refreshStatus(); }, [refreshStatus]);
  useEffect(() => {
    const handleUnauthorized = () => void refreshStatus();
    window.addEventListener("finance:unauthorized", handleUnauthorized);
    return () => window.removeEventListener("finance:unauthorized", handleUnauthorized);
  }, [refreshStatus]);

  const lock = useCallback(() => {
    setStatus((current) => current ? { ...current, isAuthenticated: false } : current);
  }, []);

  const logout = useCallback(async () => {
    lock();
    localStorage.removeItem("financeLastActivity");
    await authApi.logout().catch(() => undefined);
  }, [lock]);

  useEffect(() => {
    if (!status?.isAuthenticated) return;
    const idleMs = 10 * 60_000;
    const key = "financeLastActivity";
    let last = Date.now();
    let nextRenewal = last + 30_000;
    let timer: number;
    localStorage.setItem(key, String(last));

    const check = () => {
      window.clearTimeout(timer);
      last = Math.max(last, Number(localStorage.getItem(key)) || 0);
      const remaining = idleMs - (Date.now() - last);
      if (remaining <= 0) void logout();
      else timer = window.setTimeout(check, remaining);
    };
    const activity = () => {
      const now = Date.now();
      if (now - last >= idleMs) return check();
      if (now - last < 1000) return;
      last = now;
      localStorage.setItem(key, String(now));
      if (now >= nextRenewal) {
        nextRenewal = now + 30_000;
        void authApi.activity().catch(() => undefined);
      }
    };
    const syncTabs = (event: StorageEvent) => {
      if (event.key !== key) return;
      if (event.newValue === null) lock();
      else last = Number(event.newValue);
    };
    const events = ["keydown", "pointerdown", "pointermove", "wheel", "touchmove"];
    check();
    events.forEach((name) => window.addEventListener(name, activity, { passive: true }));
    window.addEventListener("storage", syncTabs);
    document.addEventListener("visibilitychange", check);
    return () => {
      window.clearTimeout(timer);
      events.forEach((name) => window.removeEventListener(name, activity));
      window.removeEventListener("storage", syncTabs);
      document.removeEventListener("visibilitychange", check);
    };
  }, [status?.isAuthenticated, lock, logout]);

  const value = useMemo<AuthContextValue>(() => ({
    status,
    loading,
    setup: async (password) => setStatus(await authApi.setup(password)),
    login: async (password) => setStatus(await authApi.login(password)),
    logout,
  }), [loading, status, logout]);

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const context = useContext(AuthContext);
  if (!context) throw new Error("useAuth must be used inside AuthProvider.");
  return context;
}
