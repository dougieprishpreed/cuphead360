/* Code paging's entry (console/xsdk/paging.c, tools/paging.py). A paged function's stub loads its slot
 * (lwzu: r12 = the slot's address) and jumps there; until the function's group is loaded the slot holds the group's
 * thunk, which puts the group in r0 and comes here. The caller's arguments are in r3-r10 (64-bit: the ABI keeps a
 * 64-bit value in one register) and f1-f13, its stack arguments above its stack pointer, which this frame leaves
 * alone; LR is the caller's return. ch360_page_in loads the group and returns the function's address, where this
 * jumps with everything as the caller left it. */
#ifdef CH360_PAGE_TEST32
#define SAVEG stw
#define LOADG lwz
#else
#define SAVEG std
#define LOADG ld
#endif
	.section .text.ch360_page_fault,"ax",@progbits
	.align 4
	.globl ch360_page_fault
	.type ch360_page_fault,@function
ch360_page_fault:
	stwu 1,-208(1)
	mflr 11
	stw 11,212(1)	/* the return address, where a callee keeps it: the caller's frame + 4 */
	SAVEG 3,16(1)
	SAVEG 4,24(1)
	SAVEG 5,32(1)
	SAVEG 6,40(1)
	SAVEG 7,48(1)
	SAVEG 8,56(1)
	SAVEG 9,64(1)
	SAVEG 10,72(1)
	stfd 1,80(1)
	stfd 2,88(1)
	stfd 3,96(1)
	stfd 4,104(1)
	stfd 5,112(1)
	stfd 6,120(1)
	stfd 7,128(1)
	stfd 8,136(1)
	stfd 9,144(1)
	stfd 10,152(1)
	stfd 11,160(1)
	stfd 12,168(1)
	stfd 13,176(1)
	mr 3,0	/* the group */
	mr 4,12	/* the slot's address */
	mr 5,11	/* the caller's return address (pinned: its group stays) */
	bl ch360_page_in	/* the function's address */
	mtctr 3
	LOADG 3,16(1)
	LOADG 4,24(1)
	LOADG 5,32(1)
	LOADG 6,40(1)
	LOADG 7,48(1)
	LOADG 8,56(1)
	LOADG 9,64(1)
	LOADG 10,72(1)
	lfd 1,80(1)
	lfd 2,88(1)
	lfd 3,96(1)
	lfd 4,104(1)
	lfd 5,112(1)
	lfd 6,120(1)
	lfd 7,128(1)
	lfd 8,136(1)
	lfd 9,144(1)
	lfd 10,152(1)
	lfd 11,160(1)
	lfd 12,168(1)
	lfd 13,176(1)
	lwz 11,212(1)
	mtlr 11
	addi 1,1,208
	bctr
	.size ch360_page_fault,.-ch360_page_fault
