SELECT MAX(m.period) FROM loan_month m JOIN loan l ON l.loan_id = m.loan_id WHERE 1 = 1;

select * from