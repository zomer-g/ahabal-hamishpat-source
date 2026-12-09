/**
 * The ת.ז. check digit, exactly as the server checks it (CertificateResolver.IsValidIsraeliId).
 * Up to nine digits, since a typed number may drop its leading zeroes.
 */
export function isValidIsraeliId(value: string): boolean {
  if (!/^\d{5,9}$/.test(value)) return false;
  const digits = value.padStart(9, "0");
  // All zeroes passes the arithmetic and is nobody.
  if (digits === "000000000") return false;

  let sum = 0;
  for (let i = 0; i < 9; i++) {
    const product = Number(digits[i]) * ((i % 2) + 1);
    sum += product > 9 ? product - 9 : product;
  }
  return sum % 10 === 0;
}
