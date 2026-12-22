// The times of the chosen files travel with the form (the hidden field "times", before the files): a picture without a day taken stands at its file's time. Without script there are none and it stands at the day it was added.
document.addEventListener('submit', (event) => {
  const form = event.target;
  const field = form.querySelector('input[name="times"]');
  if (!field) return;
  field.value = [...form.querySelectorAll('input[type="file"]')].flatMap((input) => [...input.files]).map((file) => file.lastModified).join(',');
}, true);
