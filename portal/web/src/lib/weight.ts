export const gramsPerPound = 453.59237;

const pounds = new Intl.NumberFormat(undefined, { maximumSignificantDigits: 5 });

export function formatWeight(kilograms: number | null | undefined) {
  return kilograms == null ? "Not known yet" : pounds.format(toPounds(kilograms)) + " lbs";
}

export const toPounds = (kilograms: number) => (kilograms * 1000) / gramsPerPound;
export const toKilograms = (lbs: number) => (lbs * gramsPerPound) / 1000;

// Where a weight came from, in words. Props are the configuration properties from the card.
export function weightSource(props: Record<string, string> | undefined, material?: string | null) {
  switch (props?.["Mass source"]) {
    case "Measured":
      return "typed in";
    case "Material":
      return material || props?.Material ? `from ${material || props?.Material}` : "from the material";
    case "SOLIDWORKS":
      return "from SOLIDWORKS";
    default:
      return null;
  }
}

// Weight in kg from the model volume SOLIDWORKS saved and a density, or null when either is missing.
export function weightFromVolume(props: Record<string, string> | undefined, densityKgM3: number | undefined) {
  const cm3 = Number(props?.["Model volume (cm3)"]);
  if (!cm3 || cm3 <= 0 || !densityKgM3 || densityKgM3 <= 0) return null;
  return (cm3 * densityKgM3) / 1_000_000;
}

// Card values the weight shows by itself, so they are not listed again.
export const WEIGHT_KEYS = ["Mass source", "Model volume (cm3)"];
