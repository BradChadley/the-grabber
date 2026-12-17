if (location.hash === '#wake') chrome.runtime.sendMessage({ page: 'wake' });
else chrome.runtime.sendMessage({ page: 'ask' }, asking => {
  if (!asking) { window.close(); return; }
  document.querySelector('em').textContent = asking.name;
  const main = document.querySelector('main'), button = document.querySelector('button'), p = document.querySelector('p');
  main.classList.add('on'); button.focus();
  // The browser only asks from a press, so nothing may be waited for between the press and the question.
  button.onclick = () => chrome.permissions.request({ origins: asking.patterns }).then(yes => {
    if (yes) chrome.runtime.sendMessage({ page: 'yes' });
    else p.textContent = 'Not allowed. Press Use it to be asked again, or close this tab.';
  }, e => { p.textContent = 'The browser would not ask: ' + e.message; });
});
