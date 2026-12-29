// Whether THIS device gets notifications: only the browser knows (its permission, its subscription, whether the app stands on the home screen), so this is read here as the base's Push.js reads it. The server has written
// every sentence; this only shows the ones that fit (data-when) and keeps the answer in a cookie of the device, so the next page stands right from the start.
const standalone = () => navigator.standalone === true || matchMedia('(display-mode: standalone)').matches;
const apple = () => /iP(hone|ad|od)/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);

async function state() {
  if (!isSecureContext) return 'insecure';
  if (apple() && !standalone()) return 'home';
  if (!('serviceWorker' in navigator) || !('PushManager' in window) || !('Notification' in window)) return 'nopush';
  if (Notification.permission === 'denied') return 'denied';
  const registration = await navigator.serviceWorker.getRegistration();
  const subscription = registration ? await registration.pushManager.getSubscription() : null;
  return subscription && Notification.permission === 'granted' ? 'on' : 'off';
}

async function show() {
  const found = document.querySelectorAll('[data-push-device]:not([data-done])');
  if (!found.length) return;
  found.forEach((box) => box.setAttribute('data-done', ''));
  const now = await state().catch(() => 'off');
  document.cookie = `fin_push=${now === 'on' ? 'on' : 'off'}; path=/; max-age=34560000; samesite=lax`;
  for (const box of found) for (const part of box.querySelectorAll('[data-when]')) part.hidden = !part.dataset.when.split(' ').includes(now);
}

new MutationObserver(show).observe(document.body, { childList: true, subtree: true });
show();
