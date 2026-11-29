import { describe, expect, it } from "vitest";
import { formatWeight, toKilograms, toPounds, weightFromVolume, weightSource } from "./weight";

describe("weight", () => {
  it("works out weight from volume and density", () => {
    expect(weightFromVolume({ "Model volume (cm3)": "100" }, 1240)).toBeCloseTo(0.124);
    expect(weightFromVolume({}, 1240)).toBeNull();
    expect(weightFromVolume({ "Model volume (cm3)": "100" }, undefined)).toBeNull();
  });

  it("says where a weight came from", () => {
    expect(weightSource({ "Mass source": "Measured" })).toBe("typed in");
    expect(weightSource({ "Mass source": "Material", Material: "ABS" })).toBe("from ABS");
    expect(weightSource({})).toBeNull();
  });

  it("turns pounds into kilograms and back", () => {
    expect(toPounds(toKilograms(2))).toBeCloseTo(2);
    expect(formatWeight(null)).toBe("Not known yet");
  });
});
