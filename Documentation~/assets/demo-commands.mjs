const targets = ["self", "ally", "enemy"]
const prefabs = ["goblin", "golem"]
const help = {
  heal: "Restore health to yourself, an ally or an enemy.",
  spawn: "Spawn a goblin or golem. Choose a count from 1 to 50.",
  help: "Run help with a command name to see what it does.",
  clear: "Clear the demo log. Watches and command history stay intact."
}
export const commands = Object.keys(help)
export const hints = {
  heal: "amount:1–100 [target:self | ally | enemy]",
  spawn: "prefab:goblin | golem [count:1–50]",
  help: "[heal | spawn | clear]",
  clear: "Clear the demo log"
}

export function createCommandHistory() {
  const lines = []
  let index = 0
  let draft = null
  return {
    record(line, fromPrompt) {
      const browsing = index < lines.length
      lines.push(line)
      if (lines.length > 50) {
        lines.shift()
        // Keep the place before the oldest entry if the displayed line expires.
        index = Math.max(-1, index - 1)
      }
      if (fromPrompt || !browsing) {
        index = lines.length
        draft = null
      }
    },
    move(step, current) {
      const next = index + step
      if (next < 0 || next > lines.length) return null
      if (index === lines.length) draft = current
      index = next
      if (index === lines.length) return draft
      const value = lines[index]
      return { value, start: value.length, end: value.length }
    }
  }
}

export function complete(line) {
  const words = line.trimStart().toLowerCase().split(/\s+/)
  const token = words.pop()
  if (!token && !words.length) return null
  let choices = []
  if (!words.length || (words[0] === "help" && words.length === 1)) choices = commands
  if (words[0] === "heal" && words.length === 2 && inRange(words[1], 100)) choices = targets
  if (words[0] === "spawn" && words.length === 1) choices = prefabs
  const match = choices.find(value => value.startsWith(token))
  return match ? line.slice(0, line.length - token.length) + match + " " : null
}

function inRange(text, limit) {
  return /^\d+$/.test(text) && Number(text) >= 1 && Number(text) <= limit
}

// Actions reads the numeric value of the field. The prompt still accepts integer tokens only.
export function previewHeal(amount, target) {
  const line = `heal ${amount} ${target}`
  const { warning } = evaluateCommand(line)
  return warning ? { warning } : { line }
}

export function evaluateCommand(line) {
  const [command, arg, option, extra] = line.trim().toLowerCase().split(/\s+/)
  switch (command) {
    case "clear":
      return arg ? { warning: "Run clear without arguments." } : { clear: true }
    case "help":
      if (!arg) return { message: "heal 1–100 [self | ally | enemy] · spawn goblin | golem [1–50] · clear · help [command]" }
      if (option || !Object.hasOwn(help, arg)) return { warning: "Try help heal, help spawn or help clear." }
      return { message: help[arg] }
    case "heal": {
      const target = option || "self"
      if (!inRange(arg, 100)) return { warning: "Enter a whole number from 1 to 100." }
      if (!targets.includes(target) || extra) return { warning: "Choose self, ally or enemy as the target." }
      return {
        message: `Healed ${target} for ${Number(arg)} HP.`,
        watch: { key: "health." + target, change: Number(arg) }
      }
    }
    case "spawn": {
      const count = option || "1"
      if (!prefabs.includes(arg) || extra) return { warning: "Try spawn golem 2." }
      if (!inRange(count, 50)) return { warning: "Enter a whole number from 1 to 50." }
      return {
        message: `Spawned ${Number(count)} × ${arg}`,
        watch: { key: "spawn.count", change: Number(count) }
      }
    }
    default:
      return { warning: "Unknown demo command. Run help to see the list." }
  }
}

// Connect only the readings collected in this page. A steady trace stays centered.
export function watchPoints(samples) {
  const low = Math.min(...samples)
  const high = Math.max(...samples)
  return samples.map((value, index) => {
    const x = samples.length === 1 ? 96 : 96 * index / (samples.length - 1)
    const y = high === low ? 12 : 22 - 20 * (value - low) / (high - low)
    return Math.round(x) + "," + Math.round(y)
  }).join(" ")
}
