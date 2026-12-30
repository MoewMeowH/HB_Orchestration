// 폰 알림을 띄운다 (폰 입구에서 "알림 켜기"를 누른 브라우저만 등록한다).
// 신호에는 내용이 없다 — 제목은 PC에서 받아 오고, 받지 못하면 새 소식이 있다고만 띄운다. 신호마다 알림이 하나는 떠 있어야 한다 (없으면 브라우저가 제 문구를 띄운다).
addEventListener("install", () => skipWaiting());
addEventListener("activate", (e) => e.waitUntil(clients.claim()));

const show = (title, tag, url, more) => registration.showNotification(title, { tag, data: url, icon: "/app-192.png", renotify: true, ...more });

const ask = (path) => fetch("/remote/notices" + path, { method: "POST", cache: "no-store", signal: AbortSignal.timeout(8000) });

async function news() {
  let list;
  try {
    const res = await ask("");
    if (res.status === 401) return show("이 기기의 알림이 꺼졌어요", "news", "/", { body: "다시 받으려면 방 목록 아래에서 알림을 켜 주세요." });
    if (!res.ok) throw new Error(String(res.status));
    list = await res.json();
  } catch {
    return show("HB Chat — 새 소식", "news", "/", { body: `PC(${location.hostname.split(".")[0]})에 닿지 못해 제목을 받지 못했어요.` });
  }
  for (const n of list) await show(n.title, n.tag, n.url, { body: n.pc });
  if (!list.length && !(await registration.getNotifications()).length) await show("그 사이 답했거나 읽었어요", "news", "/", { renotify: false, silent: true });
  await ask("/shown").catch(() => {}); // PC가 버린다 — 알리지 못했으면 다음 신호에 한 번 더 뜬다
}
let last = Promise.resolve();
addEventListener("push", (e) => e.waitUntil(last = last.then(news, news))); // 몰려온 신호는 차례로 — 같은 알림이 신호마다 울리지 않게

/** 열린 화면이 있으면 그 안에서 방을 옮긴다 (다시 불러오지 않게 — remote/Notices가 듣는다). */
async function open(url) {
  const [page] = await clients.matchAll({ type: "window", includeUncontrolled: true });
  if (!page) return clients.openWindow(url);
  page.postMessage(url); // 앞으로 나오지 못해도 방은 옮긴다
  await page.focus();
}
addEventListener("notificationclick", (e) => {
  e.notification.close();
  e.waitUntil(open(e.notification.data));
});
