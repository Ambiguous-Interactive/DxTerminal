(() => {
  "use strict"
  // Material wraps tables after the page loads. Observe the table itself so
  // the keyboard target also follows zoom, rotation and late font loads.
  const update = table => {
    const viewport = table.closest(".md-typeset__scrollwrap")
    if (!viewport) return
    if (viewport.scrollWidth <= viewport.clientWidth) {
      viewport.removeAttribute("tabindex")
      viewport.removeAttribute("role")
      viewport.removeAttribute("aria-label")
      return
    }
    const columns = Array.from(table.querySelectorAll("thead th"), cell => cell.textContent.trim())
    viewport.tabIndex = 0
    viewport.setAttribute("role", "region")
    viewport.setAttribute("aria-label", columns.join(", ") || "Scrollable table")
  }
  window.addEventListener("load", () => {
    const tables = document.querySelectorAll(".md-typeset table")
    if (!tables.length) return
    const refresh = () => tables.forEach(update)
    refresh()
    if ("ResizeObserver" in window) {
      const observer = new ResizeObserver(refresh)
      for (const table of tables) {
        observer.observe(table)
        observer.observe(table.closest(".md-typeset"))
      }
    } else {
      window.addEventListener("resize", refresh)
    }
  })
})()
