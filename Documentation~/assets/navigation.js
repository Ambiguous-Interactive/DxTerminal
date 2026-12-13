// Keep Material's scroll and keyboard handling, with the control outside the article.
window.addEventListener("load", () => {
  const title = document.querySelector(".md-header__title")
  const button = document.querySelector("button[data-md-component=top]")
  if (!title || !button) return
  button.title = button.textContent.trim()
  title.after(button)
})
