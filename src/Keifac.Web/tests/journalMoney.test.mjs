import { test } from "node:test";
import assert from "node:assert/strict";
import { fils,formatFils,sumLines } from "../src/features/accounting/journals/journalMoney.ts";
test("exact KWD arithmetic",()=>{
  assert.equal(fils("0.100")+fils("0.200"),fils("0.300"));
  assert.equal(formatFils(fils("9999999999999999.999")),"9999999999999999.999");
  assert.equal(formatFils(-1n),"-0.001");
  for(const v of ["1.0001","-1","1e2","1\n"," 1","10000000000000000",""]) assert.equal(fils(v),null);
  assert.equal(sumLines([{debit:"0.1",credit:"0"},{debit:"0.2",credit:"0"},{debit:"0",credit:"0.3"}]).valid,true);
  assert.equal(sumLines([{debit:"1",credit:"1"},{debit:"0",credit:"0"}]).valid,false);
  assert.equal(sumLines([{debit:"1",credit:"0"},{debit:"0",credit:"1.001"}]).valid,false);
});
