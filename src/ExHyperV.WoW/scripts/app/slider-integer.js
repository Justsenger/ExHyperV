export function parseSliderInteger(input, maxTyped = 0) {
  const raw = String(input).trim().replaceAll('，', ',');
  if (!/^(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)$/.test(raw)) return null;
  const value = Number(raw.replaceAll(',', ''));
  return value <= (maxTyped || 2147483647) ? value : null;
}
