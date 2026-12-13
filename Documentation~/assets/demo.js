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

  // The demo keeps its state in this page. All user text stays in text nodes.
  const input = byId("dx-input")
  const log = byId("dx-log")
  const history = []
  const hints = {
    heal: "amount:1–100 [target:self | ally | enemy]",
    spawn: "prefab:goblin | golem [count:1–50]",
    help: "List commands",
    clear: "Clear the demo log"
  }
  const commands = Object.keys(hints)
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
  const updateWatch = (index, amount) => {
    const value = byId("dx-watches").querySelectorAll("dd")[index]
    value.textContent = String(Number(value.textContent) + amount)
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
    const [command, arg, option, extra] = line.toLowerCase().split(/\s+/)
    const warn = message => append(message, "warning")
    switch (command) {
      case "clear":
        log.replaceChildren()
        break
      case "help":
        append("heal 1–100 [self | ally | enemy] · spawn goblin | golem [1–50] · clear")
        break
      case "heal": {
        const target = option || "self"
        const index = ["self", "ally", "enemy"].indexOf(target)
        if (!/^\d+$/.test(arg) || Number(arg) < 1 || Number(arg) > 100)
          return warn("Enter a whole number from 1 to 100.")
        if (index < 0 || extra) return warn("Choose self, ally or enemy as the target.")
        updateWatch(index, Number(arg))
        append(`Healed ${target} for ${Number(arg)} HP.`)
        break
      }
      case "spawn": {
        const count = option || "1"
        if (!["goblin", "golem"].includes(arg) || extra) return warn("Try spawn golem 2.")
        if (!/^\d+$/.test(count) || Number(count) < 1 || Number(count) > 50)
          return warn("Enter a whole number from 1 to 50.")
        updateWatch(3, Number(count))
        append(`Spawned ${Number(count)} × ${arg}`)
        break
      }
      default:
        warn("Unknown demo command. Run help to see the list.")
    }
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
    if (event.key === "Tab" && input.value.length > 0) {
      const completion = commands.find(c => c.startsWith(input.value.toLowerCase()))
      if (!completion) return
      event.preventDefault()
      input.value = completion + " "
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
