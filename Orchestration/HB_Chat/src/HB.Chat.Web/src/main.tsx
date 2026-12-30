import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./App";
import { Gate } from "./remote/Gate";
import { followNotices } from "./remote/Notices";
import { phone } from "./shared/nav";
import "./shared/theme.css";
import "./shared/base.css";
import "./rooms/rooms.css";
import "./chat/chat.css";
import "./chat/embeds.css";
import "./chat/sideAsk.css";
import "./chat/subWaits.css";
import "./chat/outsideAsk.css";
import "./chat/enrich.css";
import "./cards/cards.css";
import "./side/side.css";
import "./pages.css";
import "./records/records.css";
import "./remote/remote.css";
import "./layout.css"; // 좁은 창 규칙이 위 모양을 덮으므로 맨 뒤

if (phone) followNotices();
createRoot(document.getElementById("root")!).render(<StrictMode>{phone ? <Gate><App /></Gate> : <App />}</StrictMode>);
