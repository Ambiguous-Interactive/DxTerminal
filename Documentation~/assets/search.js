// Material 9.8 updates the query on keyup. Context-menu paste, dictation
// and touch input can change the text without releasing a key.
(() => {
  "use strict"
  const field = document.querySelector(".md-search__input")
  if (!field) return
  const refresh = () => field.dispatchEvent(new Event("keyup"))
  field.addEventListener("input", event => {
    if (!event.isComposing) refresh()
  })
  field.addEventListener("compositionend", refresh)
})()
