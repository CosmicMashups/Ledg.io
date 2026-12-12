// Runs before the app. A file, not an inline script: the content security policy refuses those.
(function () {
  var saved = localStorage.getItem('ledg.theme')
  var dark = saved === 'dark' || (saved !== 'light' && matchMedia('(prefers-color-scheme: dark)').matches)
  document.documentElement.dataset.theme = dark ? 'dark' : 'light'

  // still the first screen after this long: the app never arrived
  setTimeout(function () {
    var slow = document.getElementById('boot-slow')
    if (slow) slow.hidden = false
  }, 20000)
})()
