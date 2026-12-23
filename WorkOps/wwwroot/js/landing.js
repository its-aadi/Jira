(function () {
  "use strict";

  var root = document.querySelector("[data-lp-deck]");
  if (!root) return;

  var reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  var slides = Array.prototype.slice.call(root.querySelectorAll(".lp-stage-slide"));
  var stageSlides = root.querySelector(".lp-stage-slides");
  var cards = Array.prototype.slice.call(root.querySelectorAll("[data-deck]"));
  var prevBtn = root.querySelector("[data-lp-prev]");
  var nextBtn = root.querySelector("[data-lp-next]");
  var stageWrap = root.querySelector(".lp-stage-wrap");
  var currentEl = root.querySelector("[data-lp-current]");
  var totalEl = root.querySelector("[data-lp-total]");
  var count = slides.length;
  var index = 0;
  var timer = null;
  var leaveTimer = null;
  var intervalMs = 5600;
  var slideDurationMs = 620;
  var inView = true;
  var paused = false;

  if (totalEl) {
    totalEl.textContent = String(count).padStart(2, "0");
  }

  function clearLeaving() {
    slides.forEach(function (el) {
      el.classList.remove("is-leaving");
    });
  }

  function setActive(next, opts) {
    if (count === 0) return;
    opts = opts || {};
    next = ((next % count) + count) % count;
    if (next === index && !opts.force) return;

    var prev = index;
    var dir = opts.dir;
    if (!dir) {
      dir = next >= prev ? "next" : "prev";
      if (prev === count - 1 && next === 0) dir = "next";
      if (prev === 0 && next === count - 1) dir = "prev";
    }

    if (stageSlides) {
      stageSlides.setAttribute("data-dir", dir);
    }

    if (!reducedMotion && !opts.force && slides[prev]) {
      clearLeaving();
      slides[prev].classList.add("is-leaving");
      slides[prev].classList.remove("is-active");
      if (leaveTimer) window.clearTimeout(leaveTimer);
      leaveTimer = window.setTimeout(clearLeaving, slideDurationMs + 40);
    } else {
      clearLeaving();
    }

    index = next;

    slides.forEach(function (el, i) {
      var active = i === index;
      if (active) {
        el.classList.remove("is-leaving");
        el.classList.add("is-active");
      } else if (!el.classList.contains("is-leaving")) {
        el.classList.remove("is-active");
      }
      el.setAttribute("aria-hidden", active ? "false" : "true");
    });

    cards.forEach(function (el) {
      var i = Number(el.getAttribute("data-deck"));
      el.classList.toggle("is-active", i === index);
      el.setAttribute("aria-pressed", i === index ? "true" : "false");
    });

    if (currentEl) {
      currentEl.textContent = String(index + 1).padStart(2, "0");
    }
  }

  function go(delta) {
    setActive(index + delta, { dir: delta >= 0 ? "next" : "prev" });
    restartTimer();
  }

  function stopTimer() {
    if (timer) {
      window.clearInterval(timer);
      timer = null;
    }
  }

  function startTimer() {
    stopTimer();
    if (reducedMotion || !inView || paused) return;
    timer = window.setInterval(function () {
      setActive(index + 1, { dir: "next" });
    }, intervalMs);
  }

  function restartTimer() {
    stopTimer();
    startTimer();
  }

  cards.forEach(function (el) {
    el.addEventListener("click", function () {
      var i = Number(el.getAttribute("data-deck"));
      if (Number.isNaN(i) || i === index) return;
      var dir = i > index ? "next" : "prev";
      if (index === count - 1 && i === 0) dir = "next";
      if (index === 0 && i === count - 1) dir = "prev";
      setActive(i, { dir: dir });
      restartTimer();
    });
  });

  if (prevBtn) prevBtn.addEventListener("click", function () { go(-1); });
  if (nextBtn) nextBtn.addEventListener("click", function () { go(1); });

  if (stageWrap) {
    stageWrap.addEventListener("mouseenter", function () {
      paused = true;
      stopTimer();
    });
    stageWrap.addEventListener("mouseleave", function () {
      paused = false;
      startTimer();
    });
    stageWrap.addEventListener("focusin", function () {
      paused = true;
      stopTimer();
    });
    stageWrap.addEventListener("focusout", function (e) {
      if (!stageWrap.contains(e.relatedTarget)) {
        paused = false;
        startTimer();
      }
    });
    stageWrap.addEventListener("keydown", function (e) {
      if (e.key === "ArrowLeft") {
        e.preventDefault();
        go(-1);
      } else if (e.key === "ArrowRight") {
        e.preventDefault();
        go(1);
      }
    });
  }

  if ("IntersectionObserver" in window && stageWrap) {
    var io = new IntersectionObserver(
      function (entries) {
        entries.forEach(function (entry) {
          inView = entry.isIntersecting && entry.intersectionRatio > 0.25;
          if (inView) startTimer();
          else stopTimer();
        });
      },
      { threshold: [0, 0.25, 0.5] }
    );
    io.observe(stageWrap);
  }

  if (stageSlides) {
    stageSlides.setAttribute("data-dir", "next");
  }
  setActive(0, { force: true });
  requestAnimationFrame(function () {
    root.classList.add("is-ready");
  });
  startTimer();
})();
