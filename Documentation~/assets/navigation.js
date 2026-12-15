// Keep Material's scroll and keyboard handling, with the control outside the article.
window.addEventListener("load", () => {
  const title = document.querySelector(".md-header__title")
  const button = document.querySelector("button[data-md-component=top]")
  if (!title || !button) return
  button.title = button.textContent.trim()
  title.after(button)
})

// Material slides the mobile menu offscreen while its links can still receive Tab.
window.addEventListener("DOMContentLoaded", () => {
  const drawer = document.querySelector("#__drawer")
  const toggle = document.querySelector('.md-header label[for="__drawer"]')
  const sidebar = document.querySelector(".md-sidebar--primary")
  const root = sidebar?.querySelector(".md-nav--primary")
  if (!drawer || !toggle || !root) return

  // Let long API names wrap at word boundaries without adding spaces to copied identifiers.
  for (const label of sidebar.querySelectorAll(".md-nav__link > .md-ellipsis")) {
    if (label.childElementCount || !/^[A-Z][\w.<>]{14,}$/.test(label.textContent.trim())) continue
    const words = label.textContent.split(/(?=[A-Z][a-z])/)
    label.replaceChildren(...words.flatMap((word, i) => i ? [document.createElement("wbr"), word] : [word]))
  }

  // Match the drawer and table-of-contents breakpoints in Material.
  const mobile = matchMedia("(max-width: 76.234375em)")
  const toc = matchMedia("(max-width: 59.984375em)")
  const controls = sidebar.querySelectorAll("a, label[for]")
  const sections = sidebar.querySelectorAll(".md-nav__toggle ~ .md-nav")
  const toggleFor = section => section.parentElement.querySelector(":scope > .md-nav__toggle")
  // Keep Material's checkbox labels. Only their contents act as buttons.
  function trigger(label) {
    const button = document.createElement("span")
    button.setAttribute("role", "button")
    button.tabIndex = 0
    button.append(...label.childNodes)
    return label.appendChild(button)
  }
  const opener = trigger(toggle)
  opener.setAttribute("aria-label", "Navigation")
  const labels = sidebar.querySelectorAll('label[for]:not([for="__drawer"])')
  const buttons = new Map([...labels].map(label => [label, label.getAttribute("tabindex")]))

  const close = document.createElement("button")
  close.type = "button"
  close.className = "dx-nav-close"
  close.setAttribute("aria-label", "Close navigation")
  close.textContent = "×"
  close.addEventListener("click", closeMenu)
  sidebar.prepend(close)

  function closeMenu() {
    drawer.click()
    opener.focus()
  }

  function setLayout() {
    for (const [label, tab] of buttons) {
      if (mobile.matches) {
        label.removeAttribute("tabindex")
        const button = trigger(label)
        if (label.classList.contains("md-nav__title")) button.setAttribute("aria-label", `Back from ${label.textContent.trim()}`)
      } else {
        const button = label.querySelector(":scope > [role=button]")
        if (button) label.replaceChildren(...button.childNodes)
        if (tab !== null) label.setAttribute("tabindex", tab)
      }
    }
    if (!mobile.matches && drawer.checked) drawer.click()
    else update()
  }

  function update(event) {
    const open = mobile.matches && drawer.checked
    opener.setAttribute("aria-expanded", String(open))
    sidebar.inert = mobile.matches && !open
    let panel = root
    if (open) {
      const nested = ":scope > .md-nav__list > li > .md-nav__toggle:checked ~ .md-nav"
      // Desktop can expand siblings. In the drawer the last one covers the others.
      while (true) {
        const visible = [...panel.querySelectorAll(nested)].filter(section => section.offsetHeight)
        if (!visible.length) break
        panel = visible.pop()
        for (const covered of visible) toggleFor(covered).checked = false
      }
    }
    for (const section of sections) {
      if (section.hasAttribute("aria-expanded")) section.setAttribute("aria-expanded", String(toggleFor(section).checked))
      section.inert = open && !section.contains(panel)
    }
    for (const el of controls) {
      el.inert = open && el.closest(".md-nav[data-md-level], .md-nav--secondary") !== panel
    }
    if (open && event) {
      const back = panel.querySelector(":scope > .md-nav__title > [role=button]")
      const returned = event.target instanceof HTMLInputElement && !event.target.checked &&
        panel.querySelector(`label.md-nav__link[for="${event.target.id}"] > [role=button]`)
      const target = returned || (panel === root ? panel.querySelector("a.md-nav__link") : back)
      target?.focus({ preventScroll: !returned })
    }
  }

  // Own both keys so Firefox cannot also follow a link focused by the same Enter.
  document.addEventListener("keydown", event => {
    if (!mobile.matches || event.isComposing || event.defaultPrevented) return
    if (event.key === "Escape" && drawer.checked) {
      closeMenu()
    } else if ((event.key === "Enter" || event.key === " ") && (event.target === opener || buttons.has(event.target.parentElement))) {
      event.preventDefault()
      event.stopPropagation()
      if (!event.repeat) event.target.click()
    }
  })
  document.addEventListener("focusin", event => {
    const target = event.target
    if (mobile.matches && drawer.checked && !sidebar.contains(target)) drawer.click()
    // Firefox may leave only the top edge of a preview in view, with its caption below the fold.
    if (target.matches(".md-content a:focus-visible") && target.querySelector("img")) {
      target.scrollIntoView({ block: "nearest", inline: "nearest" })
    }
  })
  drawer.addEventListener("change", update)
  sidebar.addEventListener("change", update)
  mobile.addEventListener("change", setLayout)
  toc.addEventListener("change", update)
  setLayout()
})
