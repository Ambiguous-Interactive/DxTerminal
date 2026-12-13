import { commands, complete, evaluateCommand, hints, watchPoints } from "./demo-commands.mjs"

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
    views.hidden = false
    for (const button of views.querySelectorAll("button")) {
      button.addEventListener("click", () => {
        select(views, button)
        const view = button.dataset.view
        if (view === "fit") {
          shot.removeAttribute("tabindex")
          shot.scrollTo(0, 0)
          return
        }
        // Use one CSS pixel per image pixel. Leave both axes scrollable for keyboard and touch.
        shot.tabIndex = 0
        if (view === "prompt") {
          shot.scrollTo(0, shot.scrollHeight)
        } else {
          // Center the warning and error on short screens. Start after the timestamps.
          shot.scrollTo(shot.clientWidth < 760 ? 98 : 0, Math.max(0, 138 - shot.clientHeight / 2))
        }
      })
    }
  }

  // The demo keeps its state in this page. All user text stays in text nodes.
  const input = byId("dx-input")
  const log = byId("dx-log")
  const history = []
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
  let historyIndex = 0
  let draft = ""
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
  function run(raw) {
    const line = raw.trim()
    if (!line) return
    history.push(line)
    if (history.length > 50) history.shift()
    historyIndex = history.length
    draft = ""
    show("log")
    input.value = ""
    suggest()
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
    run(input.value)
  })
  byId("dx-actions").addEventListener("submit", event => {
    event.preventDefault()
    run(`heal ${byId("heal-amount").value} ${byId("heal-target").value}`)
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
    if (historyIndex === history.length) draft = input.value
    historyIndex = Math.max(0, Math.min(history.length, historyIndex + (event.key === "ArrowUp" ? -1 : 1)))
    event.preventDefault()
    input.value = history[historyIndex] ?? draft
    suggest()
    input.setSelectionRange(input.value.length, input.value.length)
  })
})()
