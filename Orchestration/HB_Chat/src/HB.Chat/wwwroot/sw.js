// 폰 알림을 띄운다 (폰 입구에서 "알림 켜기"를 누른 브라우저만 등록한다).
// 신호에는 내용이 없다 — 제목은 PC에서 받아 오고, 받지 못하면 새 소식이 있다고만 띄운다. 신호마다 알림이 하나는 떠 있어야 한다 (없으면 브라우저가 제 문구를 띄운다).
addEventListener("install", () => skipWaiting());
addEventListener("activate", (e) => e.waitUntil(clients.claim()));

const show = (title, tag, url, more) => registration.showNotification(title, { tag, data: url, icon: "/app-192.png", renotify: true, ...more });

async function news() {
  let list;
  try {
    const res = await fetch("/remote/notices", { method: "POST", cache: "no-store", signal: AbortSignal.timeout(8000) });
    if (!res.ok) throw new Error(String(res.status));
    list = await res.json();
  } catch {
    return show("HB Chat — 새 소식", "news", "/", { body: "PC에 닿지 못해 제목을 받지 못했어요." });
  }
  for (const n of list) await show(n.title, n.tag, n.url);
  if (!list.length && !(await registration.getNotifications()).length) await show("그 사이 답했거나 읽었어요", "news", "/", { renotify: false, silent: true });
}
addEventListener("push", (e) => e.waitUntil(news()));

/** 열린 화면이 있으면 그 안에서 방을 옮긴다 (다시 불러오지 않게 — remote/Notices가 듣는다). */
async function open(url) {
  const [page] = await clients.matchAll({ type: "window", includeUncontrolled: true });
  if (!page) return clients.openWindow(url);
  await page.focus();
  page.postMessage(url);
}
addEventListener("notificationclick", (e) => {
  e.notification.close();
  e.waitUntil(open(e.notification.data));
});
