export const gramsPerPound = 453.59237;

const pounds = new Intl.NumberFormat(undefined, { maximumSignificantDigits: 5 });

export function formatWeight(kilograms: number | null | undefined) {
  return kilograms == null ? "Unavailable" : pounds.format((kilograms * 1000) / gramsPerPound) + " lbs";
}
