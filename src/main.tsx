import { createRoot } from "react-dom/client";
import "@fontsource-variable/manrope";
import "./styles/app.css";
import App from "./app/App";

document.documentElement.dataset.theme = localStorage.getItem("neststay_theme") === "dark" ? "dark" : "light";
// After a release the files of the old version are gone, so a page opened for the first time in an old tab cannot load. One reload gets the new version.
// A second failure within a minute is something else, and the error screen says so.
window.addEventListener("vite:preloadError", (event) => {
  if (!navigator.onLine || Date.now() - Number(sessionStorage.getItem("neststay_reloaded")) < 60_000) return;
  event.preventDefault();
  sessionStorage.setItem("neststay_reloaded", String(Date.now()));
  location.reload();
});
createRoot(document.getElementById("root")!).render(<App />);
