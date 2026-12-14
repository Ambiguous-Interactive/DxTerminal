// Every link opens the original PNG if the dialog or its script is unavailable.
const viewer = document.querySelector("#dx-inspect")
const scenes = [...document.querySelectorAll(".dx-scene")]
if (viewer?.showModal && scenes.length) {
  const view = viewer.querySelector(".dx-inspect-view")
  const picture = view.querySelector("img")
  const title = viewer.querySelector("#dx-inspect-label")
  const position = viewer.querySelector("[data-position]")
  const original = viewer.querySelector("[data-original]")
  const zoom = viewer.querySelector("[data-zoom]")
  const sizes = viewer.querySelectorAll("[data-size]")
  let index = 0
  let size = "m"

  function display(change) {
    index = (index + change + scenes.length) % scenes.length
    const scene = scenes[index]
    const link = scene.querySelector(`.dx-scene-sizes [data-size="${size}"]`)
    const name = scene.querySelector("strong").textContent
    title.textContent = name + " · " + link.textContent
    position.textContent = (index + 1) + " / " + scenes.length
    for (const button of sizes) {
      button.setAttribute("aria-pressed", String(button.dataset.size === size))
    }
    picture.alt = name + ". " + scene.querySelector("p").textContent
    picture.src = original.href = link.href
    if (change) view.scrollTo(0, 0)
  }
  function showPixels(enabled) {
    zoom.setAttribute("aria-pressed", String(enabled))
    if (enabled) view.tabIndex = 0
    else {
      view.removeAttribute("tabindex")
      view.scrollTo(0, 0)
    }
  }
  viewer.querySelector("[data-prev]").addEventListener("click", () => display(-1))
  viewer.querySelector("[data-next]").addEventListener("click", () => display(1))
  viewer.querySelector("[data-close]").addEventListener("click", () => viewer.close())
  zoom.addEventListener("click", () => {
    showPixels(!view.hasAttribute("tabindex"))
    if (view.hasAttribute("tabindex")) view.focus()
  })
  for (const button of sizes) {
    button.addEventListener("click", () => {
      size = button.dataset.size
      display(0)
    })
  }
  viewer.addEventListener("keydown", event => {
    if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey || event.target === view) return
    if (event.key === "ArrowLeft" || event.key === "ArrowRight") {
      event.preventDefault()
      display(event.key === "ArrowLeft" ? -1 : 1)
    }
  })
  for (const [i, scene] of scenes.entries()) {
    for (const link of scene.querySelectorAll("[data-size]")) {
      link.setAttribute("aria-haspopup", "dialog")
      link.addEventListener("click", event => {
        if (event.button || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return
        index = i
        size = link.dataset.size
        showPixels(false)
        display(0)
        viewer.showModal()
        event.preventDefault()
      })
    }
  }
}
