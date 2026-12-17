// KWD exact integer fils. Never calculate monetary totals using binary floating point.
export function fils(text: string): bigint | null {
  if (text.trim() !== text || !/^[0-9]{1,16}(\.[0-9]{1,3})?$/.test(text)) return null;
  const [whole,frac=""] = text.split(".");
  return BigInt(whole)*1000n+BigInt(frac.padEnd(3,"0"));
}
export function formatFils(value: bigint): string {
  const absolute=value<0n?-value:value;
  return (value<0n?"-":"")+(absolute/1000n).toString()+"."+(absolute%1000n).toString().padStart(3,"0");
}
export function sumLines(lines: { debit:string;credit:string }[]) {
  let debit=0n,credit=0n,valid=true;
  for(const line of lines) {
    const dr=fils(line.debit),cr=fils(line.credit);
    if(dr===null||cr===null) {valid=false;continue;}
    debit+=dr;credit+=cr;
    if(!((dr>0n&&cr===0n)||(cr>0n&&dr===0n))) valid=false;
  }
  return {debit,credit,valid:valid&&lines.length>=2&&lines.length<=500&&debit>0n&&debit===credit};
}
