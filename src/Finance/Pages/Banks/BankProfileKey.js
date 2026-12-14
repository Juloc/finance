// The file choice for the private key. With script the control shows; the chosen file is read here into the text box (the key is posted as that one field, never as a file) and nothing is sent or kept by this script.
const box = document.getElementById('key-file');
const area = document.querySelector('textarea[name="privateKey"]');
if (box && area) {
  box.hidden = false;
  const input = box.querySelector('input[type="file"]');
  const error = box.querySelector('p');
  const say = (text) => { error.textContent = text; error.hidden = !text; };
  input.addEventListener('change', () => {
    say('');
    const file = input.files[0];
    if (!file) return;
    if (file.size > Number(box.dataset.max)) { input.value = ''; say(box.dataset.refused); return; }
    const reader = new FileReader();
    reader.onload = () => { area.value = String(reader.result); input.value = ''; };
    reader.onerror = () => { input.value = ''; say(box.dataset.refused); };
    reader.readAsText(file);
  });
}
