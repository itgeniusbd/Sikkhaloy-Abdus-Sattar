/* Pull-to-refresh guard (mobile Hybrid web app / PWA).
   Pulling down at the top of a page must NOT reload it (a reload drops the user's work and the page state). The old
   gesture that called location.reload() is gone; the header has a reload button instead (MainLayout, .header-reload).
   CSS (pull-to-refresh.css) sets overscroll-behavior-y: contain on html/body and the scroll containers, which stops the
   browser's own pull-to-refresh. This script is the fallback for browsers that ignore that property (iOS Safari < 16):
   a downward drag that starts at the very top and cannot scroll anything is cancelled. Normal scrolling is untouched. */
(function () {
  "use strict";
  if (window.__sikkhaloyPtrGuard) return;
  window.__sikkhaloyPtrGuard = true;

  var startY = 0;
  var startX = 0;
  var tracking = false;
  var blockedAtStart = false;

  // True only when the page and EVERY scrollable container under the finger are at their top: then a downward drag
  // cannot scroll anything and would only start the browser's pull-to-refresh.
  function atTop(target) {
    var se = document.scrollingElement || document.documentElement;
    if (se && se.scrollTop > 1) return false;
    var el = target;
    while (el && el.nodeType === 1) {
      var oy = window.getComputedStyle(el).overflowY;
      if ((oy === "auto" || oy === "scroll") && el.scrollHeight > el.clientHeight + 1 && el.scrollTop > 1) return false;
      el = el.parentNode;
    }
    return true;
  }
  document.addEventListener("touchstart", function (e) {
    tracking = false;
    if (!e.touches || e.touches.length !== 1) return;
    startY = e.touches[0].clientY;
    startX = e.touches[0].clientX;
    blockedAtStart = atTop(e.target);
    tracking = blockedAtStart;
  }, { passive: true, capture: true });

  document.addEventListener("touchmove", function (e) {
    if (!tracking || !e.touches || e.touches.length !== 1) return;
    var dy = e.touches[0].clientY - startY;
    var dx = e.touches[0].clientX - startX;
    if (dy > 4 && dy > Math.abs(dx) && e.cancelable) e.preventDefault();
  }, { passive: false, capture: true });

  document.addEventListener("touchend", function () { tracking = false; }, { passive: true, capture: true });
  document.addEventListener("touchcancel", function () { tracking = false; }, { passive: true, capture: true });
})();