import { commands, complete, createCommandHistory, evaluateCommand, hints, previewHeal, watchPoints } from "./demo-commands.mjs"

(() => {
  "use strict"
  const byId = id => document.getElementById(id)
  const address = byId("dx-address")
  const repo = address.textContent
  const select = (group, active) => {
    for (const button of group.querySelectorAll("button")) {
      button.setAttribute("aria-pressed", String(button === active))
    }
  }
  for (const button of document.querySelectorAll("[data-install]")) {
    button.addEventListener("click", () => {
      const manifest = button.dataset.install === "manifest"
      select(button.parentElement, button)
      address.textContent = manifest ? `"com.wallstop-studios.dxcommandterminal": "${repo}"` : repo
      byId("dx-instructions").textContent = manifest
        ? "Packages/manifest.json → dependencies"
        : "Package Manager → + → Add package from git URL"
    })
  }
  for (const [button, source] of [["copy-install", "dx-address"], ["copy-code", "dx-source"]]) {
    const copy = byId(button)
    let timeout
    copy.addEventListener("click", async () => {
      const content = byId(source)
      const label = copy.closest(".dx-code,.dx-install").querySelector(".dx-feedback")
      clearTimeout(timeout)
      try {
        await navigator.clipboard.writeText(content.textContent)
        label.textContent = "Copied"
      } catch {
        window.getSelection().selectAllChildren(content)
        label.textContent = "Select Copy to finish"
      }
      timeout = setTimeout(() => { label.textContent = "" }, 2200)
    })
  }

  const shot = byId("dx-shot")
  const views = document.querySelector(".dx-viewer .dx-tabs")
  if (shot && views) {
    const capture = shot.querySelector("img")
    const { logX, logY } = capture.dataset
    views.hidden = false
    function focusDetail(view) {
      if (view === "prompt") {
        shot.scrollTo(0, shot.scrollHeight)
      } else if (view === "log") {
        // Center the error and trace. Skip timestamps when space is tight.
        shot.scrollTo(shot.clientWidth < 760 ? Number(logX) : 0, Math.max(0, Number(logY) - shot.clientHeight / 2))
      }
    }
    for (const button of views.querySelectorAll("button")) {
      button.addEventListener("click", () => {
        select(views, button)
        const view = button.dataset.view
        if (view === "fit") {
          shot.removeAttribute("tabindex")
          shot.scrollTo(0, 0)
          return
        }
        shot.tabIndex = 0
        focusDetail(view)
      })
    }
    // The image can load after a click. Use the current tab even if the viewer kept its size.
    function focusSelectedDetail() {
      focusDetail(views.querySelector('[aria-pressed="true"]').dataset.view)
    }
    capture.addEventListener("load", focusSelectedDetail)
    if ("ResizeObserver" in window) {
      new ResizeObserver(focusSelectedDetail).observe(shot)
    }
  }

  // The demo keeps its state in this page. All user text stays in text nodes.
  const theme = byId("dx-demo-theme")
  const shell = theme.closest(".dx-shell")
  function previewTheme() {
    for (const { value, selected } of theme.options) {
      if (value) shell.classList.toggle(value, selected)
    }
    shell.classList.toggle("dx-themed", Boolean(theme.value))
  }
  previewTheme()
  theme.closest("label").hidden = false
  theme.addEventListener("change", previewTheme)

  const input = byId("dx-input")
  const log = byId("dx-log")
  const history = createCommandHistory()
  const hint = byId("dx-hint")
  function suggest() {
    const token = input.value.trimStart().split(/\s+/)[0].toLowerCase()
    const match = token && commands.find(command => command.startsWith(token))
    if (!match) {
      hint.textContent = "Tab to complete · ↑↓ for history · Enter to run"
      return
    }
    const title = document.createElement("b")
    title.textContent = match
    hint.replaceChildren(title, " " + hints[match])
  }
  input.addEventListener("input", suggest)
  let seconds = 0

  function show(pane) {
    const active = document.querySelector(`[data-pane="${pane}"]`)
    select(active.parentElement, active)
    for (const button of document.querySelectorAll("[data-pane]")) {
      byId(button.getAttribute("aria-controls")).hidden = button !== active
    }
    if (pane === "log") log.scrollTop = log.scrollHeight
  }
  for (const button of document.querySelectorAll("[data-pane]")) {
    button.addEventListener("click", () => show(button.dataset.pane))
  }
  const append = (text, kind = "result") => {
    const row = document.createElement("div")
    row.className = `dx-${kind}`
    const time = document.createElement("time")
    time.textContent = new Date(Date.UTC(2000, 0, 1, 12, 35, seconds++)).toISOString().slice(11, 19)
    const glyph = document.createElement("span")
    glyph.textContent = { request: "›", warning: "▲", result: "·" }[kind]
    const message = document.createElement("span")
    message.textContent = text
    row.append(time, glyph, message)
    log.append(row)
    while (log.childElementCount > 50) log.firstElementChild.remove()
    log.scrollTop = log.scrollHeight
  }
  const watchPanel = byId("dx-watches")
  const watchLimit = 12
  const watches = Array.from(watchPanel.querySelectorAll("dd"), field => {
    const name = field.previousElementSibling
    const samples = [Number(field.textContent)]
    const chart = document.createElementNS("http://www.w3.org/2000/svg", "svg")
    chart.setAttribute("aria-hidden", "true")
    chart.setAttribute("viewBox", "-2 0 100 24")
    const line = document.createElementNS(chart.namespaceURI, "polyline")
    const value = document.createElement("span")
    value.textContent = field.textContent
    chart.append(line)
    field.replaceChildren(chart, value)
    return { name, field, value, samples, line }
  })
  function updateWatches({ key, change }) {
    for (const { name, field, value, samples, line } of watches) {
      const changed = name.textContent === key
      const previous = samples[samples.length - 1]
      const current = changed ? previous + change : previous
      samples.push(current)
      if (samples.length > watchLimit) samples.shift()
      line.setAttribute("points", watchPoints(samples))
      name.classList.toggle("dx-changed", changed)
      field.classList.toggle("dx-changed", changed)
      if (changed) {
        value.textContent = String(current)
        watchPanel.querySelector(".dx-range").textContent = samples.length === watchLimit
          ? "Last " + watchLimit + " readings"
          : samples.length + " readings"
        const delta = document.createElement("b")
        delta.textContent = "+" + change
        watchPanel.querySelector("p").replaceChildren(key + " ", delta, " · " + previous + " → " + current)
      }
    }
  }
  function run(raw, fromPrompt = false) {
    const line = raw.trim()
    if (!line) return
    history.record(line, fromPrompt)
    show("log")
    // Commands from a card or example must leave the prompt draft and selection intact.
    if (fromPrompt) {
      input.value = ""
      suggest()
    }
    input.focus({preventScroll: true})
    append(line, "request")
    const result = evaluateCommand(line)
    if (result.clear) {
      log.replaceChildren()
      return
    }
    if (result.watch) updateWatches(result.watch)
    if (result.warning) append(result.warning, "warning")
    else append(result.message)
  }
  byId("dx-prompt").addEventListener("submit", event => {
    event.preventDefault()
    run(input.value, true)
  })
  const actions = byId("dx-actions")
  function previewAction() {
    const { line, warning } = previewHeal(byId("heal-amount").valueAsNumber, byId("heal-target").value)
    byId("dx-preview").value = warning || line
    return line
  }
  previewAction()
  actions.addEventListener("input", previewAction)
  // Back can restore form values after load without firing input or change.
  window.addEventListener("pageshow", () => {
    previewTheme()
    previewAction()
  })
  actions.addEventListener("submit", event => {
    event.preventDefault()
    const line = previewAction()
    if (line) run(line)
  })
  for (const button of document.querySelectorAll("[data-cmd]")) {
    button.addEventListener("click", () => run(button.dataset.cmd))
  }
  input.addEventListener("keydown", event => {
    if (event.isComposing || event.shiftKey || event.ctrlKey || event.metaKey || event.altKey) return
    if (event.key === "Tab" && input.selectionStart === input.value.length) {
      const completion = complete(input.value)
      if (!completion) return
      event.preventDefault()
      input.value = completion
      suggest()
    }
    if (event.key !== "ArrowUp" && event.key !== "ArrowDown") return
    event.preventDefault()
    const entry = history.move(event.key === "ArrowUp" ? -1 : 1, {
      value: input.value, start: input.selectionStart, end: input.selectionEnd, direction: input.selectionDirection
    })
    if (!entry) return
    input.value = entry.value
    suggest()
    input.setSelectionRange(entry.start, entry.end, entry.direction)
  })
})()
